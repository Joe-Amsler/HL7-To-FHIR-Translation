using System.Security.Cryptography;
using System.Text;
using Hl7.Fhir.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using V2Fhir.Core.Config;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Identity;
using V2Fhir.Core.Ingest;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Report;

namespace V2Fhir.Core.Pipeline;

/// <summary>The output for one message: a Bundle (null when the message failed) and its report.</summary>
public sealed record TranslationResult(Bundle? Bundle, TranslationReport Report)
{
    public bool Succeeded => Bundle is not null;
}

public sealed record PipelineOptions
{
    public OutputMode Mode { get; init; } = OutputMode.Message;

    /// <summary>Run Firely in-process validation (cardinality, invariants) on the produced Bundle.</summary>
    public bool Validate { get; init; } = true;

    /// <summary>Default charset when MSH-18 is empty.</summary>
    public Encoding DefaultCharset { get; init; } = new UTF8Encoding(false);
}

/// <summary>
/// ingest → parse → detect → map → validate → emit. Each message is isolated: an exception or parse failure produces a
/// failed <see cref="TranslationResult"/> with a structured report, and the batch continues.
/// </summary>
public sealed class TranslationPipeline
{
    private readonly SiteProfile _profile;
    private readonly MappingServices _services;
    private readonly MessageMapperRegistry _registry;
    private readonly IClock _clock;
    private readonly IIdGenerator _ids;
    private readonly ILogger _log;

    public TranslationPipeline(SiteProfile profile, IClock? clock = null, IIdGenerator? ids = null, MessageMapperRegistry? registry = null, ILogger? logger = null)
    {
        _profile = profile;
        _services = MappingServices.FromProfile(profile);
        _registry = registry ?? MessageMapperRegistry.Default;
        _clock = clock ?? new SystemClock();
        _ids = ids ?? new RandomIdGenerator();
        _log = logger ?? NullLogger.Instance;
    }

    public IEnumerable<TranslationResult> TranslateBatch(byte[] input, PipelineOptions options)
    {
        var messages = MessageSplitter.Split(input, options.DefaultCharset);
        if (messages.Count == 0)
        {
            _log.LogWarning("Input contained no messages");
        }

        foreach (var raw in messages)
        {
            yield return TranslateOne(raw, options);
        }
    }

    public TranslationResult TranslateOne(RawMessage raw, PipelineOptions options)
    {
        var hash = Hash(raw.Text);
        var issues = new List<Issue>(raw.IngestIssues);

        // LOGGING RULE: only index, hash prefix, codes and counts. Never values or identifiers.
        _log.LogDebug("Message {Index} ({Hash}) started", raw.Index, hash);

        if (issues.Any(i => i.Severity == IssueSeverity.Error))
        {
            return Failed(raw.Index, hash, null, null, options, issues);
        }

        V2Message message;
        try
        {
            var parsed = V2Parser.Parse(raw.Text, raw.Charset);
            message = parsed.Message;
            issues.AddRange(parsed.Issues);
        }
        catch (V2ParseException ex)
        {
            issues.Add(Issue.Error(ex.Code, "parse", ex.Position, ex.Message));
            _log.LogWarning("Message {Index} ({Hash}) failed to parse: {Code}", raw.Index, hash, ex.Code);
            return Failed(raw.Index, hash, null, null, options, issues);
        }

        var msh9 = message.Msh.Field(9).Rep(1);
        var code = msh9.Text(1);
        var evt = msh9.Text(2);
        if (code is null || evt is null)
        {
            issues.Add(Issue.Error(IssueCodes.MissingMessageType, "detect", new V2Position("MSH", 1, 9), "MSH-9 message code and trigger event are required"));
            return Failed(raw.Index, hash, null, null, options, issues);
        }

        var key = new MessageKey(code.Trim(), evt.Trim());
        var mapper = _registry.Find(key);
        if (mapper is null)
        {
            issues.Add(Issue.Error(IssueCodes.UnsupportedMessageType, "detect", new V2Position("MSH", 1, 9),
                "no mapper registered for this message type; supported: " + string.Join(", ", _registry.Supported)));
            _log.LogWarning("Message {Index} ({Hash}) has unsupported type {Type}", raw.Index, hash, key);
            return Failed(raw.Index, hash, key.ToString(), null, options, issues);
        }

        var ctx = new MappingContext(message, _profile, _services, options.Mode, _clock);
        try
        {
            mapper.Map(ctx);
            ZSegmentProcessor.Apply(ctx);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Exception messages from libraries may echo values, so only the type name is recorded.
            issues.AddRange(ctx.Issues);
            issues.Add(Issue.Error(IssueCodes.MapperException, "map", null, "mapper threw " + ex.GetType().Name));
            _log.LogError("Message {Index} ({Hash}) mapper failure: {ExceptionType}", raw.Index, hash, ex.GetType().Name);
            return Failed(raw.Index, hash, key.ToString(), mapper.IgMessageMap, options, issues);
        }

        issues.AddRange(ctx.Issues);
        var bundle = BundleAssembler.Assemble(ctx, _ids.NewId());

        if (options.Validate)
        {
            issues.AddRange(InProcessValidator.Validate(bundle));
        }

        var handled = mapper.HandledSegments.Concat(ctx.Profile.ZSegments.Select(z => z.Segment)).ToHashSet(StringComparer.Ordinal);
        var fields = CompletenessPass.Run(message, ctx.Claims, handled, _profile);
        var report = BuildReport(raw.Index, hash, key.ToString(), mapper.IgMessageMap, options, issues, fields,
            message.Segments.Select(s => s.Name).Where(n => !handled.Contains(n)).Distinct(StringComparer.Ordinal).ToList());

        _log.LogInformation(
            "Message {Index} ({Hash}) {Outcome}: {Entries} resources, {Unmapped} unmapped positions, {Errors} errors",
            raw.Index, hash, report.Outcome, bundle.Entry.Count, report.Summary.Unmapped, report.Summary.Errors);

        return report.Outcome == MessageOutcome.Failed ? new TranslationResult(null, report) : new TranslationResult(bundle, report);
    }

    private TranslationResult Failed(int index, string hash, string? type, string? igMap, PipelineOptions options, List<Issue> issues) =>
        new(null, BuildReport(index, hash, type, igMap, options, issues, [], []));

    private static TranslationReport BuildReport(int index, string hash, string? type, string? igMap, PipelineOptions options, List<Issue> issues, List<ReportEntry> fields, List<string> unhandled)
    {
        var errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        var warnings = issues.Count(i => i.Severity == IssueSeverity.Warning);

        // An error from parsing/detection/validation fails the message. Mapping-level errors on single
        // elements (e.g. one bad date) are reported but do not discard the rest of the message.
        var fatal = issues.Any(i => i.Severity == IssueSeverity.Error && i.Stage is "ingest" or "parse" or "detect" or "structure" or "validate" || i.Code == IssueCodes.MapperException);
        var outcome = fatal || fields.Count == 0 && errors > 0 ? MessageOutcome.Failed
            : errors > 0 ? MessageOutcome.CompletedWithErrors
            : warnings > 0 || fields.Any(f => f.Status == FieldStatus.Unmapped) ? MessageOutcome.SuccessWithWarnings
            : MessageOutcome.Success;

        return new TranslationReport
        {
            MessageIndex = index,
            MessageHash = hash,
            MessageType = type,
            IgMessageMap = igMap,
            OutputMode = options.Mode.ToString().ToLowerInvariant(),
            Outcome = outcome,
            Summary = new ReportSummary(
                fields.Count,
                fields.Count(f => f.Status == FieldStatus.Mapped),
                fields.Count(f => f.Status == FieldStatus.Ignored),
                fields.Count(f => f.Status == FieldStatus.ExplicitNull),
                fields.Count(f => f.Status == FieldStatus.Unmapped),
                errors,
                warnings),
            Issues = issues,
            UnhandledSegments = unhandled,
            Fields = fields,
        };
    }

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}

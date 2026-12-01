using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using V2Fhir.Core.Report;

namespace V2Fhir.Agent.Egress;

/// <summary>
/// The ONLY kinds of content the agent may send to the Claude API. Each type can only be constructed from sources that are
/// safe by construction; there is deliberately no payload type that wraps an arbitrary string.
/// </summary>
public abstract record Payload
{
    private protected Payload()
    {
    }

    /// <summary>Text that will be placed in the request.</summary>
    public abstract string Render();
}

/// <summary>
/// Structural metadata about a translation: positions, statuses, v2 data types, lengths, issue codes and IG map ids.
/// Built from a <see cref="TranslationReport"/> by keeping only fields whose values come from closed sets; free-text fields
/// (issue detail, reasons) are dropped because a hand-edited report could smuggle values into them.
/// </summary>
public sealed partial record StructuralInfo : Payload
{
    [GeneratedRegex(@"^[A-Z][A-Z0-9]{2}(\[\d+\](-\d+(\[\d+\](\.\d+(\.\d+)?)?)?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PositionPattern();

    [GeneratedRegex(@"^[A-Z][A-Z0-9]{2}-\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldKeyPattern();

    [GeneratedRegex(@"^[a-z]+\.[a-z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IssueCodePattern();

    [GeneratedRegex(@"^[A-Z][A-Z0-9]{2}\^[A-Z0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex MessageTypePattern();

    [GeneratedRegex(@"^[a-z0-9-]{1,80}$", RegexOptions.CultureInvariant)]
    private static partial Regex IgMapPattern();

    [GeneratedRegex(@"^[A-Za-z0-9]{1,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShapePattern();

    private readonly string _json;

    private StructuralInfo(string json) => _json = json;

    public override string Render() => _json;

    /// <param name="shapes">Optional value shapes per position (see <see cref="ValueShape"/>), computed locally.</param>
    /// <param name="problemsOnly">Send only positions that are not plainly mapped (keeps requests small); mapped ones are counted.</param>
    public static StructuralInfo FromReport(TranslationReport report, IReadOnlyDictionary<string, string>? shapes = null, bool problemsOnly = true)
    {
        var catalog = IgFieldCatalog.Instance;

        // Validate EVERY entry first, including ones not sent: a tampered report is refused outright.
        foreach (var f in report.Fields)
        {
            Checked(f.Position, PositionPattern(), "position");
            Checked(f.Field, FieldKeyPattern(), "field");
            foreach (var path in f.FhirPaths) SafePath(path);
        }

        var selected = problemsOnly ? report.Fields.Where(f => f.Status != FieldStatus.Mapped) : report.Fields;
        var fields = selected.Select(f =>
        {
            var pos = Checked(f.Position, PositionPattern(), "position");
            var info = catalog.Get(Checked(f.Field, FieldKeyPattern(), "field"));
            return new
            {
                position = pos,
                status = f.Status.ToString(),
                igFieldName = info?.Name, // from the embedded IG catalog, never from the report text
                dataType = info?.DataType,
                length = f.Length,
                igMapsCovering = problemsOnly ? null : info?.IgMaps,
                mappedTo = f.Status == FieldStatus.Mapped ? f.FhirPaths.Select(SafePath).ToList() : null,
                shape = shapes is not null && shapes.TryGetValue(pos, out var s) ? Checked(s, ShapePattern(), "shape") : null,
            };
        }).ToList();

        var doc = new
        {
            messageType = report.MessageType is null ? null : Checked(report.MessageType, MessageTypePattern(), "messageType"),
            igMessageMap = report.IgMessageMap is null ? null : Checked(report.IgMessageMap, IgMapPattern(), "IG map id"),
            outcome = report.Outcome.ToString(),
            summary = report.Summary,
            issues = report.Issues.Select(i => new
            {
                severity = i.Severity.ToString(),
                code = Checked(i.Code, IssueCodePattern(), "issue code"),
                stage = i.Stage is "ingest" or "parse" or "detect" or "structure" or "map" or "datatype" or "validate"
                    ? i.Stage
                    : throw new EgressViolationException("unknown issue stage"),
                position = i.Position?.ToString(),
            }).ToList(),
            mappedPositionsNotListed = problemsOnly ? report.Fields.Count(f => f.Status == FieldStatus.Mapped) : 0,
            unhandledSegments = report.UnhandledSegments.Select(s => Checked(s, PositionPattern(), "segment")).ToList(),
            fields,
        };
        return new StructuralInfo(JsonSerializer.Serialize(doc, Json));
    }

    /// <summary>Field keys (e.g. PID-13) that the agent should get IG context for: issues and non-mapped positions.</summary>
    public static IReadOnlyList<string> ProblemFields(TranslationReport report) =>
        report.Fields.Where(f => f.Status != FieldStatus.Mapped).Select(f => f.Field)
            .Concat(report.Issues.Where(i => i.Position is { Field: > 0 }).Select(i => i.Position!.Value.FieldKey))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    // FHIR paths are produced by our code; still, allow only path characters so nothing else can ride along.
    private static string SafePath(string p) =>
        p.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '[' or ']' or '(' or ')' or '-' or '_' or '|' or ':' or '/')
            ? p
            : throw new EgressViolationException("FHIR path contains unexpected characters");

    private static string Checked(string value, Regex pattern, string what) =>
        pattern.IsMatch(value) ? value : throw new EgressViolationException($"report {what} is not in the expected structural form");

    internal static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>
/// Content of a repository file the agent may read: source code, docs, the IG package, example config. Never test data
/// (fixtures go through <see cref="SyntheticMessage"/>), never anything outside the repository.
/// </summary>
public sealed record RepoText : Payload
{
    private static readonly string[] AllowedPrefixes = ["src/", "docs/", "ig/", "config/example.site-profile.json", "config/fhir/", "README.md", "CLAUDE.md"];
    private static readonly string[] DeniedFragments = ["/bin/", "/obj/", "testdata", ".env", "secret", "appsettings"];

    private const int MaxBytes = 200_000;

    private RepoText(string relativePath, string text)
    {
        RelativePath = relativePath;
        Text = text;
    }

    public string RelativePath { get; }

    private string Text { get; }

    public override string Render() => $"--- {RelativePath} ---\n{Text}";

    public static RepoText Load(string repoRoot, string relativePath)
    {
        var rel = relativePath.Replace('\\', '/').TrimStart('/');
        var full = Path.GetFullPath(Path.Combine(repoRoot, rel));
        var root = Path.GetFullPath(repoRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.Ordinal))
        {
            throw new EgressViolationException("path is outside the repository");
        }

        rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        if (!AllowedPrefixes.Any(p => rel.StartsWith(p, StringComparison.Ordinal)) || DeniedFragments.Any(d => rel.Contains(d, StringComparison.OrdinalIgnoreCase)))
        {
            throw new EgressViolationException("path is not on the agent's readable allowlist");
        }

        if (!File.Exists(full))
        {
            throw new FileNotFoundException("no such repository file", rel);
        }

        if (new FileInfo(full).Length > MaxBytes)
        {
            throw new EgressViolationException("file is larger than the agent read limit");
        }

        return new RepoText(rel, File.ReadAllText(full));
    }

    /// <summary>Text written in this codebase (system prompt, tool descriptions, catalogs of our own constants).</summary>
    internal static RepoText FromCode(string name, string text) => new(name, text);
}

/// <summary>
/// A synthetic test message. Can only be obtained from <see cref="SyntheticCorpus"/>, which checks the file's SHA-256
/// against the checked-in allowlist; a tampered or unknown file is refused.
/// </summary>
public sealed record SyntheticMessage : Payload
{
    internal SyntheticMessage(string name, string text, string sha256)
    {
        Name = name;
        Text = text;
        Sha256 = sha256;
    }

    public string Name { get; }

    public string Sha256 { get; }

    private string Text { get; }

    // CR segment terminators are shown as newlines so the model can read the message.
    public override string Render() => $"--- synthetic fixture {Name} (sha256 {Sha256[..12]}) ---\n{Text.Replace('\r', '\n')}";
}

public sealed class EgressViolationException(string message) : Exception(message);

/// <summary>Allowlisted synthetic fixtures (content-addressed by SHA-256).</summary>
public sealed class SyntheticCorpus
{
    private readonly string _testDataDir;
    private readonly HashSet<string> _allowed;

    private SyntheticCorpus(string testDataDir, HashSet<string> allowed)
    {
        _testDataDir = testDataDir;
        _allowed = allowed;
    }

    public const string AllowlistFile = "synthetic-allowlist.json";

    public static SyntheticCorpus Load(string testDataDir)
    {
        var path = Path.Combine(testDataDir, AllowlistFile);
        var doc = JsonDocument.Parse(File.ReadAllText(path));
        var hashes = doc.RootElement.GetProperty("fixtures").EnumerateObject().Select(p => p.Value.GetString()!).ToHashSet(StringComparer.Ordinal);
        return new SyntheticCorpus(testDataDir, hashes);
    }

    public IEnumerable<string> Names() =>
        Directory.EnumerateFiles(_testDataDir, "*.hl7", SearchOption.AllDirectories)
            .Where(f => _allowed.Contains(Sha256(File.ReadAllBytes(f))))
            .Select(f => Path.GetRelativePath(_testDataDir, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

    /// <summary>Returns the fixture only if its bytes hash to an allowlisted value.</summary>
    public SyntheticMessage? TryGet(string relativeName)
    {
        var full = Path.GetFullPath(Path.Combine(_testDataDir, relativeName));
        if (!full.StartsWith(Path.GetFullPath(_testDataDir), StringComparison.Ordinal) || !File.Exists(full))
        {
            return null;
        }

        var bytes = File.ReadAllBytes(full);
        var hash = Sha256(bytes);
        return _allowed.Contains(hash) ? new SyntheticMessage(relativeName, Encoding.UTF8.GetString(bytes), hash) : null;
    }

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

/// <summary>
/// A value's shape: character classes with runs collapsed (A = letters, 9 = digits, x = anything else), capped at 8
/// symbols. "MRN12345" → "A9"; "1980-01-02" → "9x9x9". Lets the agent reason about formats without seeing values.
/// </summary>
public static class ValueShape
{
    public static string Of(string value)
    {
        var sb = new StringBuilder();
        foreach (var ch in value)
        {
            var c = char.IsAsciiLetter(ch) ? 'A' : char.IsAsciiDigit(ch) ? '9' : 'x';
            if (sb.Length == 0 || sb[^1] != c) sb.Append(c);
            if (sb.Length == 8) break;
        }

        return sb.ToString();
    }
}

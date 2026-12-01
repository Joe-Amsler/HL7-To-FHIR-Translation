using System.Text.Json;
using System.Text.Json.Serialization;

namespace V2Fhir.Core.Config;

/// <summary>
/// All site-specific behaviour. Nothing site-specific may be hard-coded in mappers.
/// Loaded from JSON (see <c>config/example.site-profile.json</c>) and validated by <see cref="Validate"/>.
/// </summary>
public sealed record SiteProfile
{
    /// <summary>Namespace for deterministic UUIDv5 resource ids. Changing it changes every generated id.</summary>
    public required Guid IdNamespace { get; init; }

    /// <summary>IANA zone used for DTM values without an offset (MD-005). Null = never assume a zone.</summary>
    public string? DefaultTimeZone { get; init; }

    /// <summary>Bundle.identifier.system for MSH-10 (IG MSH[Bundle]: "to be determined by the implementer").</summary>
    public required string MessageControlIdSystem { get; init; }

    /// <summary>The software doing the transformation (Provenance-Transformation agent; IG: "the organization owning or device performing").</summary>
    public required TransformerInfo Transformer { get; init; }

    /// <summary>Maps v2 assigning authorities (HD) to FHIR Identifier.system URIs.</summary>
    public IReadOnlyList<IdentifierSystemRule> IdentifierSystems { get; init; } = [];

    /// <summary>CX-5 identifier type codes that identify a patient for resource identity, in priority order.</summary>
    public IReadOnlyList<string> PatientIdentityTypes { get; init; } = ["MR"];

    /// <summary>Maps CWE.3 coding-system names (beyond the built-in HL7 table 0396 list) to URIs.</summary>
    public IReadOnlyDictionary<string, string> CodingSystems { get; init; } = new Dictionary<string, string>();

    /// <summary>Additions to the IG vocabulary ConceptMaps for local codes.</summary>
    public IReadOnlyList<CodeMapOverride> CodeMapOverrides { get; init; } = [];

    /// <summary>Per-site Z-segment handling. Z-segments without a rule are reported as unmapped.</summary>
    public IReadOnlyList<ZSegmentRule> ZSegments { get; init; } = [];

    /// <summary>
    /// PID-19 (SSN) identifier. The IG row is realm-specific ("If in the US ... SS"; elsewhere "SB"), so it is config.
    /// Defaults to the IG's US mapping. Set to null to leave PID-19 unmapped.
    /// </summary>
    public NationalIdRule? Pid19 { get; init; } = new() { System = "http://hl7.org/fhir/sid/us-ssn", TypeCode = "SS" };

    /// <summary>
    /// ContactPoint.system to assume when an XTN has a number but neither XTN.3 (equipment type) nor XTN.4 (email),
    /// as in many pre-v2.7 feeds. A site assumption, so it is config; null = such telecoms are reported and not emitted (MD-027).
    /// </summary>
    public string? DefaultTelecomSystem { get; init; }

    /// <summary>Standard fields the site deliberately ignores, e.g. "PID-19" (with a reason for the report).</summary>
    public IReadOnlyList<IgnoredField> IgnoredFields { get; init; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static SiteProfile Load(string path) => Parse(File.ReadAllText(path));

    public static SiteProfile Parse(string json)
    {
        SiteProfile? p;
        try
        {
            p = JsonSerializer.Deserialize<SiteProfile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new SiteProfileException($"site profile is not valid JSON for the schema: {ex.Message}");
        }

        if (p is null)
        {
            throw new SiteProfileException("site profile is empty");
        }

        var errors = p.Validate();
        return errors.Count == 0 ? p : throw new SiteProfileException("site profile is invalid: " + string.Join("; ", errors));
    }

    /// <summary>Resolves <see cref="DefaultTimeZone"/>; null when not configured.</summary>
    public TimeZoneInfo? ResolveTimeZone() =>
        DefaultTimeZone is null ? null : TimeZoneInfo.FindSystemTimeZoneById(DefaultTimeZone);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (IdNamespace == Guid.Empty) errors.Add("idNamespace must be a non-empty UUID");
        if (!IsAbsoluteUri(MessageControlIdSystem)) errors.Add("messageControlIdSystem must be an absolute URI");
        if (DefaultTimeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(DefaultTimeZone, out _))
            errors.Add("defaultTimeZone is not a known IANA time zone");
        if (string.IsNullOrWhiteSpace(Transformer.Name)) errors.Add("transformer.name is required");
        if (DefaultTelecomSystem is not null && DefaultTelecomSystem is not ("phone" or "fax" or "email" or "pager" or "url" or "sms" or "other"))
            errors.Add("defaultTelecomSystem must be a FHIR contact-point-system code");

        foreach (var r in IdentifierSystems)
        {
            if (r.NamespaceId is null && r.UniversalId is null) errors.Add("identifierSystems: each rule needs namespaceId and/or universalId");
            if (!IsAbsoluteUri(r.System)) errors.Add("identifierSystems: system must be an absolute URI");
        }

        foreach (var (name, uri) in CodingSystems)
        {
            if (!IsAbsoluteUri(uri)) errors.Add($"codingSystems: '{name}' must map to an absolute URI");
        }

        foreach (var o in CodeMapOverrides)
        {
            if (string.IsNullOrWhiteSpace(o.Reason)) errors.Add($"codeMapOverrides: a reason is required ({o.ConceptMap})");
        }

        foreach (var z in ZSegments)
        {
            if (z.Segment.Length != 3 || z.Segment[0] != 'Z') errors.Add("zSegments: segment must be a 3-character Z-segment name");
            foreach (var f in z.Fields)
            {
                if (f.Action == ZFieldAction.Ignore && string.IsNullOrWhiteSpace(f.Reason)) errors.Add($"zSegments: {z.Segment}-{f.Field} ignore needs a reason");
                if (f.Action == ZFieldAction.Extension && (!IsAbsoluteUri(f.Url) || f.Target is null))
                    errors.Add($"zSegments: {z.Segment}-{f.Field} extension needs an absolute url and a target");
            }
        }

        foreach (var i in IgnoredFields)
        {
            if (string.IsNullOrWhiteSpace(i.Reason)) errors.Add($"ignoredFields: {i.Field} needs a reason");
        }

        return errors;
    }

    private static bool IsAbsoluteUri(string? s) => s is not null && Uri.TryCreate(s, UriKind.Absolute, out _);
}

public sealed class SiteProfileException(string message) : Exception(message);

public sealed record TransformerInfo
{
    public required string Name { get; init; }

    public string? Version { get; init; }

    /// <summary>Optional organisation operating the transformer.</summary>
    public string? OrganizationName { get; init; }
}

/// <summary>Matches an HD (namespace id and/or universal id) and gives the Identifier.system to use.</summary>
public sealed record IdentifierSystemRule
{
    public string? NamespaceId { get; init; }

    public string? UniversalId { get; init; }

    public required string System { get; init; }
}

public sealed record CodeMapOverride
{
    /// <summary>IG ConceptMap id, e.g. <c>table-hl70001-to-administrative-gender</c>.</summary>
    public required string ConceptMap { get; init; }

    public required string Code { get; init; }

    public required string TargetCode { get; init; }

    public required string TargetSystem { get; init; }

    /// <summary>Must be true to replace a code the IG already maps (otherwise only additions are allowed).</summary>
    public bool Override { get; init; }

    public required string Reason { get; init; }
}

public enum ZFieldAction
{
    Ignore,
    Extension,
}

public enum ZTarget
{
    Patient,
    Encounter,
    MessageHeader,
}

public sealed record ZSegmentRule
{
    public required string Segment { get; init; }

    public IReadOnlyList<ZFieldRule> Fields { get; init; } = [];
}

public sealed record ZFieldRule
{
    public required int Field { get; init; }

    public required ZFieldAction Action { get; init; }

    public string? Reason { get; init; }

    public ZTarget? Target { get; init; }

    public string? Url { get; init; }

    /// <summary>FHIR primitive for the extension value. M1 supports <c>string</c> and <c>code</c>.</summary>
    public string ValueType { get; init; } = "string";
}

public sealed record NationalIdRule
{
    public required string System { get; init; }

    /// <summary>HL7 v2-0203 identifier type code, e.g. SS or SB.</summary>
    public required string TypeCode { get; init; }
}

public sealed record IgnoredField
{
    /// <summary>Field key such as <c>PID-19</c>.</summary>
    public required string Field { get; init; }

    public required string Reason { get; init; }
}

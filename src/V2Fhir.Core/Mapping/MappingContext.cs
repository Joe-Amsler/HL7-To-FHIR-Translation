using Hl7.Fhir.Model;
using V2Fhir.Core.Config;
using V2Fhir.Core.DataTypes;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Identity;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Mapping;

public enum OutputMode
{
    /// <summary>Bundle.type = message (IG MSH[Bundle]). Default.</summary>
    Message,

    /// <summary>Bundle.type = transaction with conditional create/update (see docs/mapping-decisions.md MD-010).</summary>
    Transaction,
}

/// <summary>How an entry is written in transaction mode.</summary>
public sealed record RequestPlan(Bundle.HTTPVerb Method, string Url, string? IfNoneExist)
{
    /// <summary>Plain create (event records such as MessageHeader, Provenance; or no stable identifier).</summary>
    public static RequestPlan Create(string type) => new(Bundle.HTTPVerb.POST, type, null);

    /// <summary>Conditional update: <c>PUT Type?identifier=system|value</c>. Snapshot semantics (replaces the resource).</summary>
    public static RequestPlan ConditionalUpdate(string type, string? system, string? value) =>
        new(Bundle.HTTPVerb.PUT, $"{type}?{IdentifierQuery(system, value)}", null);

    /// <summary>Conditional create: <c>POST</c> with <c>ifNoneExist</c>; never overwrites richer server data.</summary>
    public static RequestPlan ConditionalCreate(string type, string? system, string? value) =>
        new(Bundle.HTTPVerb.POST, type, IdentifierQuery(system, value));

    // Callers only build conditional plans for identifiers that have both a system and a value.
    private static string IdentifierQuery(string? system, string? value) =>
        "identifier=" + Uri.EscapeDataString(system ?? throw new ArgumentNullException(nameof(system)))
        + "%7C" + Uri.EscapeDataString(value ?? throw new ArgumentNullException(nameof(value)));
}

/// <summary>A resource placed in the output, with its deterministic id and transaction plan.</summary>
public sealed class OutputEntry(Resource resource, Guid id, string naturalKey, RequestPlan plan)
{
    public Resource Resource { get; } = resource;

    public Guid Id { get; } = id;

    public string NaturalKey { get; } = naturalKey;

    public RequestPlan Plan { get; set; } = plan;

    public string FullUrl => "urn:uuid:" + Id.ToString("D");

    public ResourceReference Reference(string? display = null) => new(FullUrl) { Display = display };
}

/// <summary>A claim that a v2 position was mapped (or deliberately ignored).</summary>
public sealed record Claim(V2Position Position, string? FhirPath, string? IgMap, string? IgnoreReason);

/// <summary>
/// State for translating one message. Mappers add resources and <b>claim</b> every position they consume;
/// the completeness pass reports every populated position nobody claimed as Unmapped.
/// </summary>
public sealed class MappingContext
{
    private readonly List<OutputEntry> _entries = [];
    private readonly Dictionary<(string Type, string Key), OutputEntry> _byKey = [];
    private readonly List<Claim> _claims = [];

    public MappingContext(V2Message message, SiteProfile profile, MappingServices services, OutputMode mode, IClock clock)
    {
        Message = message;
        Profile = profile;
        Services = services;
        Mode = mode;
        Clock = clock;
    }

    public V2Message Message { get; }

    public SiteProfile Profile { get; }

    public MappingServices Services { get; }

    public OutputMode Mode { get; }

    public IClock Clock { get; }

    public TemporalConverter Time => Services.Time;

    public ConceptMapRegistry Maps => Services.Maps;

    public CodingSystems Systems => Services.Systems;

    public List<Issue> Issues { get; } = [];

    public IReadOnlyList<OutputEntry> Entries => _entries;

    public IReadOnlyList<Claim> Claims => _claims;

    /// <summary>Bundle.identifier (IG MSH[Bundle]: MSH-10).</summary>
    public Identifier? BundleIdentifier { get; set; }

    /// <summary>Bundle.timestamp (IG MSH[Bundle]: MSH-7), FHIR instant text.</summary>
    public DateTimeOffset? BundleTimestamp { get; set; }

    /// <summary>Records that <paramref name="position"/> (and everything under it) was mapped to <paramref name="fhirPath"/>.</summary>
    public void Claim(V2Position position, string fhirPath, string igMap) => _claims.Add(new Claim(position, fhirPath, igMap, null));

    /// <summary>Withdraws claims on exactly this position (used when a value turns out not to be usable after all).</summary>
    public void Unclaim(V2Position position) => _claims.RemoveAll(c => c.Position == position);

    /// <summary>Records that <paramref name="position"/> was deliberately not mapped.</summary>
    public void Ignore(V2Position position, string reason) => _claims.Add(new Claim(position, null, null, reason));

    public void Warn(string code, V2Position? pos, string detail, string stage = "map") => Issues.Add(Issue.Warning(code, stage, pos, detail));

    public void Error(string code, V2Position? pos, string detail, string stage = "map") => Issues.Add(Issue.Error(code, stage, pos, detail));

    public void Info(string code, V2Position? pos, string detail, string stage = "map") => Issues.Add(Issue.Info(code, stage, pos, detail));

    /// <summary>
    /// Adds a resource, or returns the existing entry with the same type and natural key (e.g. the same doctor in PV1-7 and PV1-17).
    /// </summary>
    public OutputEntry Add(Resource resource, string naturalKey, RequestPlan plan)
    {
        var type = resource.TypeName;
        if (_byKey.TryGetValue((type, naturalKey), out var existing))
        {
            return existing;
        }

        var entry = new OutputEntry(resource, Services.Ids.Create(type, naturalKey), naturalKey, plan);
        _entries.Add(entry);
        _byKey[(type, naturalKey)] = entry;
        return entry;
    }

    /// <summary>Marks the current state so a mapper can abandon a resource it cannot complete.</summary>
    public Checkpoint Mark() => new(_claims.Count, _entries.Count);

    /// <summary>
    /// Undoes claims and entries added since <paramref name="mark"/> (issues are kept). Used when a required FHIR element
    /// turns out to be missing: the resource is not emitted and its source fields go back to Unmapped, so the report stays honest.
    /// </summary>
    public void Rollback(Checkpoint mark)
    {
        _claims.RemoveRange(mark.Claims, _claims.Count - mark.Claims);
        for (var i = _entries.Count - 1; i >= mark.Entries; i--)
        {
            _byKey.Remove((_entries[i].Resource.TypeName, _entries[i].NaturalKey));
            _entries.RemoveAt(i);
        }
    }

    public OutputEntry? Find(string type, string naturalKey) => _byKey.GetValueOrDefault((type, naturalKey));

    /// <summary>The first entry of a resource type (the "primary" Patient/Encounter of an ADT message).</summary>
    public OutputEntry? First<T>()
        where T : Resource => _entries.FirstOrDefault(e => e.Resource is T);

    /// <summary>A stable per-message key part, for resources that have no business identifier.</summary>
    public string MessageKey =>
        (Message.Msh.Field(3).Rep(1).Text(1) ?? string.Empty) + "|" + (Message.Msh.Field(10).Value.Text ?? string.Empty);
}

public readonly record struct Checkpoint(int Claims, int Entries);

/// <summary>Stateless services shared across messages.</summary>
public sealed class MappingServices(TemporalConverter time, ConceptMapRegistry maps, CodingSystems systems, ResourceIdFactory ids)
{
    public TemporalConverter Time { get; } = time;

    public ConceptMapRegistry Maps { get; } = maps;

    public CodingSystems Systems { get; } = systems;

    public ResourceIdFactory Ids { get; } = ids;

    public static MappingServices FromProfile(SiteProfile profile) =>
        new(
            new TemporalConverter(profile.ResolveTimeZone()),
            ConceptMapRegistry.LoadEmbedded(profile.CodeMapOverrides),
            new CodingSystems(profile.CodingSystems),
            new ResourceIdFactory(profile.IdNamespace));
}

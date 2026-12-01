using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using V2Fhir.Core.Config;

namespace V2Fhir.Core.Terminology;

public enum MapOutcome
{
    /// <summary>The ConceptMap maps the code.</summary>
    Mapped,

    /// <summary>The ConceptMap lists the code with no target (equivalence "unmatched"): the IG says there is no equivalent.</summary>
    Unmatched,

    /// <summary>The code is not in the ConceptMap at all.</summary>
    NotInMap,
}

public sealed record MapTarget(string System, string Code, string? Display, bool FromSiteOverride);

public sealed record MapResult(MapOutcome Outcome, IReadOnlyList<MapTarget> Targets)
{
    public MapTarget? First => Targets.Count > 0 ? Targets[0] : null;

    /// <summary>The first target in the given code system, if any.</summary>
    public MapTarget? InSystem(string system) => Targets.FirstOrDefault(t => t.System == system);
}

/// <summary>
/// Vocabulary ConceptMaps from the IG package (embedded resources <c>ig.ConceptMap-table-*.json</c>), with site additions.
/// Lookups are case-sensitive, as v2 codes are.
/// </summary>
public sealed class ConceptMapRegistry
{
    private readonly FrozenDictionary<string, FrozenDictionary<string, MapResult>> _maps;

    /// <summary>
    /// MD-027: table 0202 "CP" (cellular or mobile phone) gets ContactPoint.system = phone; the IG map gives only use = mobile,
    /// and FHIR requires a system whenever a value is present.
    /// </summary>
    private static readonly (string Map, string Code, string System, string Target)[] Supplements =
    [
        ("table-hl70202-to-contact-point-system", "CP", "http://hl7.org/fhir/contact-point-system", "phone"),
    ];

    private ConceptMapRegistry(FrozenDictionary<string, FrozenDictionary<string, MapResult>> maps) => _maps = maps;

    public static ConceptMapRegistry LoadEmbedded(IReadOnlyList<CodeMapOverride>? overrides = null)
    {
        var asm = typeof(ConceptMapRegistry).Assembly;
        var maps = new Dictionary<string, Dictionary<string, MapResult>>(StringComparer.Ordinal);
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("ig.ConceptMap-table-", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var doc = JsonDocument.Parse(stream);
            var id = doc.RootElement.GetProperty("id").GetString()!;
            maps[id] = ReadGroups(doc.RootElement);
        }

        // Project supplements to IG maps, each a documented deviation in docs/mapping-decisions.md.
        foreach (var (mapId, code, system, target) in Supplements)
        {
            var existing = maps[mapId].GetValueOrDefault(code) ?? new MapResult(MapOutcome.NotInMap, []);
            maps[mapId][code] = new MapResult(MapOutcome.Mapped, [.. existing.Targets, new MapTarget(system, target, null, false)]);
        }

        foreach (var o in overrides ?? [])
        {
            if (!maps.TryGetValue(o.ConceptMap, out var map))
            {
                throw new SiteProfileException($"codeMapOverrides: unknown ConceptMap '{o.ConceptMap}'");
            }

            if (map.TryGetValue(o.Code, out var existing) && existing.Outcome == MapOutcome.Mapped && !o.Override)
            {
                throw new SiteProfileException(
                    $"codeMapOverrides: '{o.ConceptMap}' already maps a code; set override=true with a reason to replace an IG mapping");
            }

            map[o.Code] = new MapResult(MapOutcome.Mapped, [new MapTarget(o.TargetSystem, o.TargetCode, null, true)]);
        }

        return new ConceptMapRegistry(maps.ToFrozenDictionary(kv => kv.Key, kv => kv.Value.ToFrozenDictionary(StringComparer.Ordinal), StringComparer.Ordinal));
    }

    public bool Contains(string conceptMapId) => _maps.ContainsKey(conceptMapId);

    public MapResult Translate(string conceptMapId, string code)
    {
        if (!_maps.TryGetValue(conceptMapId, out var map))
        {
            throw new ArgumentException($"ConceptMap '{conceptMapId}' is not loaded", nameof(conceptMapId));
        }

        return map.TryGetValue(code, out var r) ? r : new MapResult(MapOutcome.NotInMap, []);
    }

    private static Dictionary<string, MapResult> ReadGroups(JsonElement root)
    {
        var result = new Dictionary<string, (List<MapTarget> Targets, bool Unmatched)>(StringComparer.Ordinal);
        foreach (var group in root.GetProperty("group").EnumerateArray())
        {
            var targetSystem = group.TryGetProperty("target", out var ts) ? ts.GetString() : null;
            foreach (var el in group.GetProperty("element").EnumerateArray())
            {
                var code = el.GetProperty("code").GetString()!;
                if (!result.TryGetValue(code, out var entry))
                {
                    entry = ([], false);
                }

                foreach (var t in el.TryGetProperty("target", out var targets) ? targets.EnumerateArray() : default)
                {
                    var eq = t.TryGetProperty("equivalence", out var e) ? e.GetString() : null;
                    if (eq is "unmatched" or "disjoint" || !t.TryGetProperty("code", out var tc) || targetSystem is null)
                    {
                        entry.Unmatched = true;
                        continue;
                    }

                    entry.Targets.Add(new MapTarget(targetSystem, tc.GetString()!, t.TryGetProperty("display", out var d) ? d.GetString() : null, false));
                }

                result[code] = entry;
            }
        }

        return result.ToDictionary(
            kv => kv.Key,
            kv => new MapResult(kv.Value.Targets.Count > 0 ? MapOutcome.Mapped : kv.Value.Unmatched ? MapOutcome.Unmatched : MapOutcome.NotInMap, kv.Value.Targets),
            StringComparer.Ordinal);
    }
}

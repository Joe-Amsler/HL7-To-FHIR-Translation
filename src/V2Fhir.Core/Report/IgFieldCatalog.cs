using System.Collections.Frozen;
using System.Text.Json;

namespace V2Fhir.Core.Report;

/// <summary>Field metadata from the IG segment ConceptMaps (name, v2 data type, which IG maps cover it).</summary>
public sealed record IgFieldInfo(string Field, string? Name, string? DataType, IReadOnlyList<string> IgMaps);

/// <summary>
/// Index over the IG 1.0.0 segment ConceptMaps (embedded <c>ig.ConceptMap-segment-*.json</c>).
/// Used to describe report entries and to tell the agent which IG maps an unmapped field appears in.
/// </summary>
public sealed class IgFieldCatalog
{
    private readonly FrozenDictionary<string, IgFieldInfo> _fields;

    private IgFieldCatalog(FrozenDictionary<string, IgFieldInfo> fields) => _fields = fields;

    public static IgFieldCatalog Instance { get; } = Load();

    public IgFieldInfo? Get(string fieldKey) => _fields.GetValueOrDefault(fieldKey);

    private static IgFieldCatalog Load()
    {
        var asm = typeof(IgFieldCatalog).Assembly;
        var acc = new SortedDictionary<string, (string? Name, string? Type, SortedSet<string> Maps)>(StringComparer.Ordinal);
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith("ig.ConceptMap-segment-", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var s = asm.GetManifestResourceStream(res)!;
            using var doc = JsonDocument.Parse(s);
            var mapId = doc.RootElement.GetProperty("id").GetString()!;
            foreach (var g in doc.RootElement.GetProperty("group").EnumerateArray())
            {
                foreach (var el in g.GetProperty("element").EnumerateArray())
                {
                    var code = el.GetProperty("code").GetString()!;
                    if (!code.Contains('-', StringComparison.Ordinal))
                    {
                        continue; // segment-level rows ("MSH") are not field rows
                    }

                    if (!acc.TryGetValue(code, out var e))
                    {
                        e = (null, null, new SortedSet<string>(StringComparer.Ordinal));
                    }

                    e.Name ??= el.TryGetProperty("display", out var d) ? d.GetString() : null;
                    e.Type ??= ReadType(el);
                    e.Maps.Add(mapId);
                    acc[code] = e;
                }
            }
        }

        return new IgFieldCatalog(acc.ToFrozenDictionary(kv => kv.Key, kv => new IgFieldInfo(kv.Key, kv.Value.Name, kv.Value.Type, kv.Value.Maps.ToList()), StringComparer.Ordinal));
    }

    private static string? ReadType(JsonElement el)
    {
        if (!el.TryGetProperty("extension", out var exts))
        {
            return null;
        }

        foreach (var ext in exts.EnumerateArray())
        {
            foreach (var sub in ext.TryGetProperty("extension", out var subs) ? subs.EnumerateArray() : default)
            {
                if (sub.GetProperty("url").GetString() == "type" && sub.TryGetProperty("valueCode", out var v))
                {
                    return v.GetString();
                }
            }
        }

        return null;
    }
}

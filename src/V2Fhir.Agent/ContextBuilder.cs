using System.Text;
using System.Text.Json;
using V2Fhir.Agent.Egress;
using V2Fhir.Core.Report;

namespace V2Fhir.Agent;

/// <summary>
/// Assembles the context for a request locally and deterministically, so the model does not have to spend turns (and
/// tokens) reading whole files. Everything here is repository content (IG ConceptMaps, decision headings): no message data.
/// </summary>
public static class ContextBuilder
{
    private const int MaxRowsPerField = 12;

    /// <summary>The IG 1.0.0 rows for exactly these fields (e.g. PID-13), one line each, from the segment maps that cover them.</summary>
    public static RepoText IgRowsFor(string repoRoot, IEnumerable<string> fieldKeys)
    {
        var sb = new StringBuilder("IG 1.0.0 rows for the fields in question (field -> FHIR target | condition | note):\n");
        foreach (var field in fieldKeys)
        {
            var info = IgFieldCatalog.Instance.Get(field);
            if (info is null)
            {
                sb.Append(field).AppendLine(": no IG segment map covers this field (site-defined or out of IG scope)");
                continue;
            }

            sb.Append(field).Append(' ').Append(info.Name).Append(" (").Append(info.DataType).AppendLine(")");
            foreach (var mapId in info.IgMaps)
            {
                var path = Path.Combine(repoRoot, "ig", "hl7.fhir.uv.v2mappings-1.0.0", $"ConceptMap-{mapId}.json");
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var rows = 0;
                foreach (var el in doc.RootElement.GetProperty("group").EnumerateArray().SelectMany(g => g.GetProperty("element").EnumerateArray()))
                {
                    if (el.GetProperty("code").GetString() != field) continue;
                    foreach (var t in el.TryGetProperty("target", out var ts) ? ts.EnumerateArray() : default)
                    {
                        if (++rows > MaxRowsPerField) break;
                        sb.Append("  [").Append(mapId).Append("] -> ").Append(t.TryGetProperty("code", out var c) ? c.GetString() : "(no target)");
                        if (MappedVia(t) is { } via) sb.Append(" via ").Append(via);
                        foreach (var d in t.TryGetProperty("dependsOn", out var deps) ? deps.EnumerateArray() : default)
                        {
                            sb.Append(" | if ").Append(d.TryGetProperty("value", out var v) ? v.GetString() : string.Empty);
                        }

                        if (t.TryGetProperty("comment", out var note) && note.GetString() is { Length: > 0 } n)
                        {
                            sb.Append(" | ").Append(n.Length > 200 ? n[..200] + "…" : n);
                        }

                        sb.AppendLine();
                    }
                }
            }
        }

        return RepoText.FromCode("ig-rows", sb.ToString());
    }

    /// <summary>The vocabulary ConceptMap a row uses (TypeInfo extension "mappedVia"), e.g. table-hl70001-to-administrative-gender.</summary>
    private static string? MappedVia(JsonElement target)
    {
        foreach (var ext in target.TryGetProperty("extension", out var exts) ? exts.EnumerateArray() : default)
        {
            foreach (var sub in ext.TryGetProperty("extension", out var subs) ? subs.EnumerateArray() : default)
            {
                if (sub.GetProperty("url").GetString() != "mappedVia") continue;
                foreach (var prop in sub.EnumerateObject())
                {
                    if (prop.Name.StartsWith("value", StringComparison.Ordinal) && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        return prop.Value.GetString()!.Replace("ConceptMap/", string.Empty, StringComparison.Ordinal);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Headings of docs/mapping-decisions.md plus the deferred-rows list: enough to cite decisions without the full text.</summary>
    public static RepoText DecisionIndex(string repoRoot)
    {
        var lines = File.ReadAllLines(Path.Combine(repoRoot, "docs", "mapping-decisions.md"));
        var deferredStart = Array.FindIndex(lines, l => l.StartsWith("## Deferred IG rows", StringComparison.Ordinal));
        var sb = new StringBuilder("docs/mapping-decisions.md (headings; deferred rows listed in full):\n");
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("### MD-", StringComparison.Ordinal) || (deferredStart >= 0 && i >= deferredStart && lines[i].StartsWith("- `", StringComparison.Ordinal)))
            {
                sb.AppendLine(lines[i]);
            }
        }

        return RepoText.FromCode("decision-index", sb.ToString());
    }
}

using V2Fhir.Core.Mapping;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Report;

/// <summary>
/// Classifies every populated leaf of the message as Mapped / Ignored / ExplicitNull / Unmapped from the mappers' claims.
/// This is what guarantees "never silently drop data": a position nobody claimed is always reported.
/// </summary>
public static class CompletenessPass
{
    public static List<ReportEntry> Run(V2Message message, IReadOnlyList<Claim> claims, IReadOnlySet<string> handledSegments, Config.SiteProfile profile)
    {
        var entries = new List<ReportEntry>();
        var catalog = IgFieldCatalog.Instance;

        foreach (var (pos, value) in message.PopulatedLeaves())
        {
            var fieldKey = pos.FieldKey;
            var info = catalog.Get(fieldKey);
            var covering = claims.Where(c => c.Position.Covers(pos)).ToList();
            var mapped = covering.Where(c => c.FhirPath is not null).ToList();
            var ignored = covering.FirstOrDefault(c => c.IgnoreReason is not null);
            var length = value.Text?.Length ?? 0;

            FieldStatus status;
            string? reason = null;
            if (mapped.Count > 0)
            {
                status = value.IsExplicitNull ? FieldStatus.ExplicitNull : FieldStatus.Mapped;
                if (value.IsExplicitNull) reason = "sender sent \"\"; element omitted (MD-002)";
            }
            else if (ignored is not null)
            {
                status = FieldStatus.Ignored;
                reason = ignored.IgnoreReason;
            }
            else if (profile.IgnoredFields.FirstOrDefault(i => i.Field == fieldKey) is { } siteIgnore)
            {
                status = FieldStatus.Ignored;
                reason = "site configuration: " + siteIgnore.Reason;
            }
            else
            {
                status = FieldStatus.Unmapped;
                reason = !handledSegments.Contains(pos.Segment)
                    ? pos.Segment.StartsWith('Z') ? "Z-segment with no site rule" : "segment not handled by this message mapper yet"
                    : "no mapping implemented for this position";
            }

            entries.Add(new ReportEntry(
                pos.ToString(),
                fieldKey,
                info?.Name,
                info?.DataType,
                length,
                status,
                mapped.Select(c => c.FhirPath!).Distinct(StringComparer.Ordinal).ToList(),
                mapped.Select(c => c.IgMap!).Distinct(StringComparer.Ordinal).ToList(),
                status == FieldStatus.Unmapped && info is not null
                    ? reason + "; IG maps this field in: " + string.Join(", ", info.IgMaps)
                    : reason));
        }

        return entries;
    }
}

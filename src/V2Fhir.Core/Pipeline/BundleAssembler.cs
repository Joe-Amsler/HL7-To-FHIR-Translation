using Hl7.Fhir.Model;
using V2Fhir.Core.Mapping;

namespace V2Fhir.Core.Pipeline;

/// <summary>
/// Builds the output Bundle from the mapped entries.
/// <list type="bullet">
/// <item><b>message</b> (IG MSH[Bundle]): MessageHeader is entry[0], as FHIR requires; no entry.request.</item>
/// <item><b>transaction</b>: same resources, each with its <see cref="RequestPlan"/> (conditional update/create) (MD-010).</item>
/// </list>
/// Entries use <c>urn:uuid:</c> fullUrls built from deterministic ids; Resource.id is left empty so the receiver assigns ids.
/// </summary>
public static class BundleAssembler
{
    public static Bundle Assemble(MappingContext ctx, Guid bundleId)
    {
        var bundle = new Bundle
        {
            Id = bundleId.ToString("D"),
            Type = ctx.Mode == OutputMode.Message ? Bundle.BundleType.Message : Bundle.BundleType.Transaction,
            Identifier = ctx.BundleIdentifier,
            Timestamp = ctx.BundleTimestamp,
        };

        var ordered = ctx.Mode == OutputMode.Message
            ? ctx.Entries.Where(e => e.Resource is MessageHeader).Concat(ctx.Entries.Where(e => e.Resource is not MessageHeader))
            : ctx.Entries;

        foreach (var e in ordered)
        {
            var entry = new Bundle.EntryComponent { FullUrl = e.FullUrl, Resource = e.Resource };
            if (ctx.Mode == OutputMode.Transaction)
            {
                entry.Request = new Bundle.RequestComponent
                {
                    Method = e.Plan.Method,
                    Url = e.Plan.Url,
                    IfNoneExist = e.Plan.IfNoneExist,
                };
            }

            bundle.Entry.Add(entry);
        }

        return bundle;
    }
}

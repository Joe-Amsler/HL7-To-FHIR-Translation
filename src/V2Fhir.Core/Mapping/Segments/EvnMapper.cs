using Hl7.Fhir.Model;
using V2Fhir.Core.Mapping.DataTypes;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Mapping.Segments;

/// <summary>
/// EVN → Provenance[3] targeting the MessageHeader (IG EVN[Provenance]); agent falls back to MSH-22/MSH-4
/// when EVN-5 is empty (IG MSH[Provenance-Operator]).
/// FHIR modelling: Provenance records who did what and when to the target resources; EVN-2 "recorded date/time"
/// is exactly Provenance.recorded, EVN-6 "event occurred" is Provenance.occurred.
/// </summary>
[IgMap(IgMaps.EvnProvenance)]
[IgMap(IgMaps.MshProvenanceOperator)]
public static class EvnMapper
{
    public static void Map(MappingContext ctx, V2Segment evn, OutputEntry messageHeader)
    {
        const string ig = IgMaps.EvnProvenance;
        var p = evn.Position;

        if (evn.Field(1).IsPopulated)
        {
            ctx.Ignore(p.WithField(1), "EVN-1 event type code is retained for backward compatibility only and duplicates MSH-9.2");
        }

        var mark = ctx.Mark();
        var recorded = V2Read.TakeInstant(ctx, evn.Field(2).Rep(1).Comp(1), "Provenance.recorded", ig);
        if (recorded is null)
        {
            V2Read.RequiredMissing(ctx, p.WithField(2), "Provenance.recorded", "event Provenance not created; other EVN fields left unmapped");
            return;
        }

        // IG: IF EVN-5 NOT VALUED AND (MSH-22 IS VALUED OR MSH-4 IS VALUED) → agent from the MSH.
        var fallbackOrg = ctx.Entries.FirstOrDefault(e => e.Resource is Organization && e.NaturalKey.StartsWith("xon|", StringComparison.Ordinal))
                          ?? ctx.Find("Organization", HdKey(ctx.Message.Msh.Field(4).Rep(1)));
        if (!evn.Field(5).HasValue && fallbackOrg is null)
        {
            V2Read.RequiredMissing(ctx, p.WithField(5), "Provenance.agent", "no EVN-5, MSH-22 or MSH-4; event Provenance not created");
            ctx.Rollback(mark);
            return;
        }

        var prov = new Provenance { Target = [messageHeader.Reference()] };
        var msg = ctx.Message.Msh.Field(9).Rep(1);
        prov.Activity = new CodeableConcept { Coding = [new Coding { Display = $"event - {V2Read.Peek(msg, 1)}^{V2Read.Peek(msg, 2)}" }] };

        foreach (var rep in evn.Field(4).ValuedRepetitions)
        {
            if (CodeConverter.ToCodeableConcept(ctx, rep, "Provenance.reason", 62) is { } reason)
            {
                prov.Reason.Add(reason);
            }
        }

        foreach (var rep in evn.Field(5).ValuedRepetitions)
        {
            if (EntityConverters.ToPractitioner(ctx, rep, "Provenance.agent.who(Practitioner)") is { } pr)
            {
                prov.Agent.Add(new Provenance.AgentComponent { Who = pr.Reference() });
            }
        }

        if (prov.Agent.Count == 0 && fallbackOrg is not null)
        {
            prov.Agent.Add(new Provenance.AgentComponent { Who = fallbackOrg.Reference() });
        }

        if (V2Read.TakeDateTime(ctx, evn.Field(6).Rep(1).Comp(1), "Provenance.occurredDateTime", ig) is { } occurred)
        {
            prov.Occurred = new FhirDateTime(occurred);
        }

        var facility = evn.Field(7).Rep(1);
        if (facility.HasValue)
        {
            // IG HD[Location]: HD.1 → name, HD.2 → identifier.value.
            var loc = new Location { Name = V2Read.Take(ctx, facility, 1, "Provenance.location(Location).name", "datatype-hd-to-location") };
            if (V2Read.Take(ctx, facility, 2, "Provenance.location(Location).identifier.value", "datatype-hd-to-location") is { } uid)
            {
                loc.Identifier.Add(new Identifier { Value = uid });
            }

            prov.Location = ctx.Add(loc, $"evn-facility|{V2Read.Peek(facility, 1)}|{V2Read.Peek(facility, 2)}", RequestPlan.Create("Location")).Reference();
        }

        if (prov.Agent.Count == 0)
        {
            // EVN-5 was present but held no usable person and there is no MSH fallback.
            V2Read.RequiredMissing(ctx, p.WithField(5), "Provenance.agent", "event Provenance not created");
            ctx.Rollback(mark);
            return;
        }

        prov.RecordedElement = new Instant(DateTimeOffset.Parse(recorded, System.Globalization.CultureInfo.InvariantCulture));
        ctx.Add(prov, "prov-event|" + ctx.MessageKey, RequestPlan.Create("Provenance"));
    }

    private static string HdKey(V2Repetition hd) => $"hd|{V2Read.Peek(hd, 1)}|{V2Read.Peek(hd, 2)}|{V2Read.Peek(hd, 3)}";
}

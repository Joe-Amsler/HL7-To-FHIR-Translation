using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Mapping.Segments;

namespace V2Fhir.Core.Mapping.Messages;

/// <summary>
/// ADT^A01 (admit/visit notification) per IG message map ADT_A01 → Bundle.
/// Milestone 1 maps MSH, EVN, PID and PV1. All other segments of the ADT_A01 structure (PD1, NK1, PV2, OBX, AL1, DG1,
/// PR1, GT1, IN1...) are left to the completeness pass, which reports every populated field in them as Unmapped.
/// </summary>
[IgMap(IgMaps.AdtA01)]
public sealed class AdtA01Mapper : IMessageMapper
{
    public IReadOnlyCollection<MessageKey> Handles { get; } = [new("ADT", "A01")];

    public string IgMessageMap => IgMaps.AdtA01;

    public IReadOnlySet<string> HandledSegments { get; } = new HashSet<string>(StringComparer.Ordinal) { "MSH", "EVN", "PID", "PV1" };

    public void Map(MappingContext ctx)
    {
        var m = ctx.Message;
        var header = MshMapper.Map(ctx);

        if (m.First("EVN") is { } evn)
        {
            EvnMapper.Map(ctx, evn, header);
        }
        else
        {
            // EVN is required by v2 but only feeds Provenance; we accept its absence with a warning (MD-026).
            ctx.Warn(IssueCodes.MissingRequiredSegment, new Parsing.V2Position("EVN", 1), "ADT_A01 requires an EVN segment; event Provenance not created");
        }

        var pid = m.First("PID");
        if (pid is null)
        {
            ctx.Error(IssueCodes.MissingRequiredSegment, new Parsing.V2Position("PID", 1), "ADT_A01 requires a PID segment", stage: "structure");
            return;
        }

        var patient = PidMapper.Map(ctx, pid);
        var mh = (MessageHeader)header.Resource;
        mh.Focus.Add(patient.Reference());

        if (m.First("PV1") is { } pv1)
        {
            var encounter = Pv1Mapper.Map(ctx, pv1, patient);
            mh.Focus.Add(encounter.Reference());
        }
        else
        {
            ctx.Error(IssueCodes.MissingRequiredSegment, new Parsing.V2Position("PV1", 1), "ADT_A01 requires a PV1 segment", stage: "structure");
        }

        // A second PID/PV1/EVN in one message is not part of the ADT_A01 structure: left Unmapped by the completeness pass.
        MshMapper.AddTransformationProvenance(ctx);
    }
}

using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Mapping.DataTypes;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Mapping.Segments;

/// <summary>
/// PV1 → Encounter (IG PV1[Encounter]) and the Patient VIP flag (IG PV1[Patient]).
/// FHIR modelling: Encounter.class (R4: a single Coding, required) is the v2 patient class; Encounter.status is derived
/// from PV1-2 / PV1-45 per the IG. Locations are references to Location resources, each with a status saying whether
/// the patient is there now (active), was (completed), will be (planned) or a bed is held (reserved).
/// </summary>
[IgMap(IgMaps.Pv1Encounter)]
[IgMap(IgMaps.Pv1Patient)]
public static class Pv1Mapper
{
    private const string Ig = IgMaps.Pv1Encounter;
    private const string ParticipationType = "http://terminology.hl7.org/CodeSystem/v3-ParticipationType";

    public static OutputEntry Map(MappingContext ctx, V2Segment pv1, OutputEntry patient)
    {
        var p = pv1.Position;
        var enc = new Encounter { Subject = patient.Reference() };

        if (pv1.Field(1).IsPopulated) ctx.Ignore(p.WithField(1), "set ID: segment sequence number, no FHIR meaning");

        var patientClass = V2Read.Peek(pv1.Field(2).Rep(1), 1);
        ClassAndStatus(ctx, enc, pv1);

        AddLocation(ctx, enc, pv1.Field(3).Rep(1), "Encounter.location[1]",
            patientClass == "P" ? Encounter.EncounterLocationStatus.Planned : Encounter.EncounterLocationStatus.Active, bedStatus: pv1.Field(40));
        AddLocation(ctx, enc, pv1.Field(6).Rep(1), "Encounter.location[2]", Encounter.EncounterLocationStatus.Completed);
        AddLocation(ctx, enc, pv1.Field(11).Rep(1), "Encounter.location[3]", Encounter.EncounterLocationStatus.Active);
        AddLocation(ctx, enc, pv1.Field(42).Rep(1), "Encounter.location[4]", Encounter.EncounterLocationStatus.Reserved);

        foreach (var rep in pv1.Field(4).ValuedRepetitions)
        {
            if (CodeConverter.ToCodeableConcept(ctx, rep, "Encounter.type", 7, "table-hl70007-to-v2-0007") is { } t) enc.Type.Add(t);
        }

        if (IdentifierConverter.FromCx(ctx, pv1.Field(5).Rep(1), "Encounter.hospitalization.preAdmissionIdentifier") is { } pre)
        {
            Hosp(enc).PreAdmissionIdentifier = pre;
        }

        Participants(ctx, enc, pv1.Field(7), "ATND", "attender");
        Participants(ctx, enc, pv1.Field(8), "REF", "referrer");
        Participants(ctx, enc, pv1.Field(9), "CON", "consultant");
        Participants(ctx, enc, pv1.Field(17), "ADM", "admitter");
        Participants(ctx, enc, pv1.Field(52), "PART", "Participation");

        enc.ServiceType = CodeConverter.ToCodeableConcept(ctx, pv1.Field(10).Rep(1), "Encounter.serviceType", 69, "table-hl70069-to-service-type");

        if (CodeConverter.ToCodeableConcept(ctx, pv1.Field(13).Rep(1), "Encounter.hospitalization.reAdmission", 92, "table-hl70092-to-v2-0092") is { } re)
            Hosp(enc).ReAdmission = re;
        if (CodeConverter.ToCodeableConcept(ctx, pv1.Field(14).Rep(1), "Encounter.hospitalization.admitSource", 23) is { } src)
            Hosp(enc).AdmitSource = src;
        foreach (var rep in pv1.Field(15).ValuedRepetitions)
        {
            if (CodeConverter.ToCodeableConcept(ctx, rep, "Encounter.hospitalization.specialArrangement", 9) is { } sa) Hosp(enc).SpecialArrangement.Add(sa);
        }

        // PV1-16 VIP: mapped at encounter level. The IG also offers Patient.extension(patient-importance) "if person level VIP";
        // v2 does not say which, so we do not duplicate it onto the Patient (MD-020).
        if (CodeConverter.ToCodeableConcept(ctx, pv1.Field(16).Rep(1), "Encounter.hospitalization.specialCourtesy", 99) is { } vip)
            Hosp(enc).SpecialCourtesy.Add(vip);

        foreach (var rep in pv1.Field(19).Repetitions)
        {
            if (IdentifierConverter.FromCx(ctx, rep, "Encounter.identifier") is { } vn)
            {
                // IG: PV1-19 identifier type is VN (visit number).
                vn.Type ??= new CodeableConcept(CodingSystems.V2Table(203), "VN", "visit number");
                enc.Identifier.Add(vn);
            }
        }

        foreach (var rep in pv1.Field(50).Repetitions)
        {
            if (IdentifierConverter.FromCx(ctx, rep, "Encounter.identifier") is { } alt) enc.Identifier.Add(alt);
        }

        if (CodeConverter.ToCodeableConcept(ctx, pv1.Field(36).Rep(1), "Encounter.hospitalization.dischargeDisposition", 112) is { } dd)
            Hosp(enc).DischargeDisposition = dd;
        foreach (var rep in pv1.Field(38).ValuedRepetitions)
        {
            if (CodeConverter.ToCodeableConcept(ctx, rep, "Encounter.hospitalization.dietPreference", 114) is { } diet) Hosp(enc).DietPreference.Add(diet);
        }

        enc.Period = V2Read.Period(ctx, pv1.Field(44).Rep(1).Comp(1), pv1.Field(45).Rep(1).Comp(1), "Encounter.period", Ig);

        return AddEncounter(ctx, enc, pv1);
    }

    private static void ClassAndStatus(MappingContext ctx, Encounter enc, V2Segment pv1)
    {
        var classComp = pv1.Field(2).Rep(1).Comp(1);
        var code = classComp.Value.Text?.Trim();

        if (code is not null)
        {
            var r = ctx.Maps.Translate("table-hl70004-to-v3-actcode", code);
            if (r.First is { } t)
            {
                enc.Class = new Coding(t.System, t.Code, t.Display);
                ctx.Claim(V2Read.LeafPos(classComp), "Encounter.class", "table-hl70004-to-v3-actcode");
            }
            else
            {
                // Not in the IG map (a site-local class): we cannot assert it is a v2-0004 or ActCode code. Encounter.class is
                // required, so use the nullFlavor and leave PV1-2 Unmapped; a site codeMapOverride fixes it properly (MD-021).
                enc.Class = new Coding("http://terminology.hl7.org/CodeSystem/v3-NullFlavor", "UNK", "unknown");
                ctx.Warn(IssueCodes.UnmappedCode, V2Read.LeafPos(classComp),
                    "patient class not in IG ConceptMap table-hl70004-to-v3-actcode or site overrides; Encounter.class set to v3-NullFlavor#UNK");
            }
        }
        else
        {
            // Encounter.class is 1..1. IG guidance: a nullFlavor is preferred when the source is empty (MD-021).
            if (classComp.Value.IsExplicitNull) ctx.Claim(V2Read.LeafPos(classComp), "Encounter.class", Ig);
            enc.Class = new Coding("http://terminology.hl7.org/CodeSystem/v3-NullFlavor", "UNK", "unknown");
            ctx.Warn(IssueCodes.NullFlavorUsed, pv1.Position.WithField(2), "PV1-2 patient class is empty; Encounter.class set to v3-NullFlavor#UNK");
        }

        if (pv1.Field(45).HasValue)
        {
            enc.Status = Encounter.EncounterStatus.Finished; // IG: IF PV1-45 VALUED → status = finished
            return;
        }

        var status = code is null ? null : CodeConverter.TranslateCode(ctx, classComp, "Encounter.status", "table-hl70004-to-encounter-status", "http://hl7.org/fhir/encounter-status");
        if (status is not null)
        {
            enc.Status = Hl7.Fhir.Utility.EnumUtility.ParseLiteral<Encounter.EncounterStatus>(status);
        }
        else
        {
            // Encounter.status is 1..1; "unknown" is the FHIR code for exactly this situation.
            enc.Status = Encounter.EncounterStatus.Unknown;
            ctx.Warn(IssueCodes.RequiredSourceMissing, pv1.Position.WithField(2), "Encounter.status could not be derived from PV1-2/PV1-45; set to 'unknown'");
        }
    }

    private static void AddLocation(MappingContext ctx, Encounter enc, V2Repetition pl, string path, Encounter.EncounterLocationStatus status, V2Field? bedStatus = null)
    {
        if (EntityConverters.ToLocation(ctx, pl, $"{path}.location") is not { } loc)
        {
            return;
        }

        enc.Location.Add(new Encounter.LocationComponent { Location = loc.Reference(), Status = status });

        // IG: PV1-40 bed status → location[1] Location.operationalStatus, if PV1-3.2 or PV1-3.3 is valued.
        if (bedStatus is not null && (V2Read.Valued(pl, 2) || V2Read.Valued(pl, 3)))
        {
            // PV1-40 is IS before v2.7 and CWE after: CWE.2 is the display; CWE.3 is consumed if it names table 0116.
            var bs = bedStatus.Rep(1);
            var code = CodeConverter.TranslateCode(ctx, bs.Comp(1), $"{path}.location(Location.operationalStatus)", "table-hl70116-to-v2-0116", CodingSystems.V2Table(116));
            if (code is not null)
            {
                var opStatus = new Coding(CodingSystems.V2Table(116), code) { Display = V2Read.Take(ctx, bs, 2, $"{path}.location(Location.operationalStatus).display", Ig) };
                if (V2Read.Peek(bs, 3) is "HL70116") V2Read.Take(ctx, bs, 3, $"{path}.location(Location.operationalStatus).system", Ig);
                ((Location)loc.Resource).OperationalStatus = opStatus;
            }
        }
    }

    private static void Participants(MappingContext ctx, Encounter enc, V2Field field, string code, string text)
    {
        foreach (var rep in field.ValuedRepetitions)
        {
            if (EntityConverters.ToPractitioner(ctx, rep, $"Encounter.participant({code}).individual") is { } pr)
            {
                enc.Participant.Add(new Encounter.ParticipantComponent
                {
                    Type = [new CodeableConcept(ParticipationType, code, text)],
                    Individual = pr.Reference(),
                });
            }
        }
    }

    private static Encounter.HospitalizationComponent Hosp(Encounter enc) => enc.Hospitalization ??= new Encounter.HospitalizationComponent();

    /// <summary>Encounter identity: PV1-19 visit number with a system → conditional update (MD-010).</summary>
    private static OutputEntry AddEncounter(MappingContext ctx, Encounter enc, V2Segment pv1)
    {
        var vn = enc.Identifier.FirstOrDefault(i => i.System is not null && i.Value is not null);
        if (vn is not null)
        {
            return ctx.Add(enc, $"id|{vn.System}|{vn.Value}", RequestPlan.ConditionalUpdate("Encounter", vn.System, vn.Value));
        }

        ctx.Warn(IssueCodes.NoStableIdentity, pv1.Position.WithField(19),
            "no PV1-19 visit number with a resolvable system; Encounter identity is scoped to this message and transaction mode will create it unconditionally");
        return ctx.Add(enc, $"msg|{ctx.MessageKey}|pv1|{pv1.Occurrence}", RequestPlan.Create("Encounter"));
    }
}

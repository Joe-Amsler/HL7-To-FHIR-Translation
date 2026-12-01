using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Mapping.DataTypes;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Mapping.Segments;

/// <summary>
/// PID → Patient (IG PID[Patient]) and Account (IG PID[Account]).
/// FHIR modelling: every patient identifier (PID-2/3/4/19/20) becomes a Patient.identifier with a system URI, so a
/// receiver can match patients; identity of the Patient resource itself comes from the configured identifier type (MD-010).
/// </summary>
[IgMap(IgMaps.PidPatient)]
[IgMap(IgMaps.PidAccount)]
public static class PidMapper
{
    private const string Ig = IgMaps.PidPatient;

    public static OutputEntry Map(MappingContext ctx, V2Segment pid)
    {
        var p = pid.Position;
        var patient = new Patient();

        if (pid.Field(1).IsPopulated) ctx.Ignore(p.WithField(1), "set ID: segment sequence number, no FHIR meaning");

        // Identifiers: PID-2, PID-3, PID-4 (CX), PID-19 (SSN), PID-20 (DLN)
        foreach (var f in new[] { 2, 3, 4 })
        {
            foreach (var rep in pid.Field(f).Repetitions)
            {
                if (IdentifierConverter.FromCx(ctx, rep, "Patient.identifier") is { } id) patient.Identifier.Add(id);
            }
        }

        if (ctx.Profile.Pid19 is { } ssnRule && V2Read.Take(ctx, pid.Field(19).Rep(1), 1, "Patient.identifier.value", Ig) is { } ssn)
        {
            patient.Identifier.Add(new Identifier(ssnRule.System, ssn) { Type = new CodeableConcept(CodingSystems.V2Table(203), ssnRule.TypeCode) });
        }

        if (DriverLicence(ctx, pid.Field(20).Rep(1)) is { } dl) patient.Identifier.Add(dl);

        // Names: PID-5 (legal / primary), PID-9 (alias)
        foreach (var f in new[] { 5, 9 })
        {
            foreach (var rep in pid.Field(f).Repetitions)
            {
                patient.Name.AddRange(DemographicConverters.ToHumanNames(ctx, rep, "Patient.name"));
            }
        }

        // PID-6 mother's maiden name → extension (IG XPN[String]: the family name)
        if (V2Read.Take(ctx, pid.Field(6).Rep(1).Comp(1).AsComposite(), 1, "Patient.extension(patient-mothersMaidenName)", Ig) is { } maiden)
        {
            patient.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/patient-mothersMaidenName", new FhirString(maiden)));
        }

        BirthDate(ctx, patient, pid.Field(7).Rep(1).Comp(1));

        patient.Gender = CodeConverter.ToEnum<AdministrativeGender>(ctx, pid.Field(8).Rep(1).Comp(1), "Patient.gender",
            "table-hl70001-to-administrative-gender", "http://hl7.org/fhir/administrative-gender");

        // Addresses: PID-11, with PID-12 county per the IG conditions
        foreach (var rep in pid.Field(11).Repetitions)
        {
            if (DemographicConverters.ToAddress(ctx, rep, "Patient.address") is { } a) patient.Address.Add(a);
        }

        County(ctx, patient, pid);

        foreach (var rep in pid.Field(13).Repetitions)
        {
            if (DemographicConverters.ToContactPoint(ctx, rep, "Patient.telecom", ContactPoint.ContactPointUse.Home) is { } cp) patient.Telecom.Add(cp);
        }

        foreach (var rep in pid.Field(14).Repetitions)
        {
            if (DemographicConverters.ToContactPoint(ctx, rep, "Patient.telecom", ContactPoint.ContactPointUse.Work) is { } cp) patient.Telecom.Add(cp);
        }

        foreach (var rep in pid.Field(40).Repetitions)
        {
            if (DemographicConverters.ToContactPoint(ctx, rep, "Patient.telecom", null) is { } cp) patient.Telecom.Add(cp);
        }

        // PID-15 primary language (IG vocabulary: "unspecified_mapping" → v2 table 0296 as-is)
        if (CodeConverter.ToCodeableConcept(ctx, pid.Field(15).Rep(1), "Patient.communication.language", 296) is { } lang)
        {
            patient.Communication.Add(new Patient.CommunicationComponent { Language = lang });
        }

        patient.MaritalStatus = CodeConverter.ToCodeableConcept(ctx, pid.Field(16).Rep(1), "Patient.maritalStatus", 2, "table-hl70002-to-v3-maritalstatus");

        if (CodeConverter.ToCodeableConcept(ctx, pid.Field(17).Rep(1), "Patient.extension(patient-religion)", 6, "table-hl70006-to-v3-religiousaffiliation") is { } religion)
        {
            patient.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/patient-religion", religion));
        }

        if (V2Read.Take(ctx, pid.Field(23).Rep(1), 1, "Patient.extension(patient-birthPlace).valueAddress.text", Ig) is { } birthPlace)
        {
            patient.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/patient-birthPlace", new Address { Text = birthPlace }));
        }

        MultipleBirth(ctx, patient, pid);

        foreach (var rep in pid.Field(26).Repetitions)
        {
            ComplexCodeExtension(ctx, patient, rep, "patient-citizenship", 171);
        }

        ComplexCodeExtension(ctx, patient, pid.Field(28).Rep(1), "patient-nationality", 212);

        Deceased(ctx, patient, pid);

        var entry = AddPatient(ctx, patient, pid);
        Account(ctx, pid, entry);
        return entry;
    }

    /// <summary>
    /// Patient identity: the first identifier whose type is in <c>patientIdentityTypes</c> and that has a system.
    /// Transaction mode then uses PUT Patient?identifier=system|value (conditional update, MD-010).
    /// </summary>
    private static OutputEntry AddPatient(MappingContext ctx, Patient patient, V2Segment pid)
    {
        Identifier? key = null;
        foreach (var type in ctx.Profile.PatientIdentityTypes)
        {
            key = patient.Identifier.FirstOrDefault(i => i.System is not null && i.Value is not null
                && i.Type?.Coding.Any(c => c.Code == type) == true);
            if (key is not null) break;
        }

        if (key is not null)
        {
            return ctx.Add(patient, $"id|{key.System}|{key.Value}", RequestPlan.ConditionalUpdate("Patient", key.System, key.Value));
        }

        ctx.Warn(IssueCodes.NoStableIdentity, pid.Position.WithField(3),
            "no patient identifier of a configured identity type with a resolvable system; Patient identity is scoped to this message and transaction mode will create it unconditionally");
        return ctx.Add(patient, $"msg|{ctx.MessageKey}|pid|{pid.Occurrence}", RequestPlan.Create("Patient"));
    }

    private static void BirthDate(MappingContext ctx, Patient patient, V2Component c)
    {
        var pos = V2Read.LeafPos(c);
        if (c.Value.IsExplicitNull)
        {
            ctx.Claim(pos, "Patient.birthDate", Ig);
            return;
        }

        var dt = V2Fhir.Core.DataTypes.TemporalConverter.Read(c.Value, pos, ctx.Issues);
        if (dt is null) return;

        patient.BirthDate = dt.ToFhirDate();
        ctx.Claim(pos, "Patient.birthDate", Ig);

        // IG: IF PID-7 LENGTH GREATER THAN 8 → patient-birthTime extension with the full dateTime.
        if (c.Value.Text!.Trim().Length > 8 && ctx.Time.ToDateTime(dt, pos, ctx.Issues) is { } full && full.Contains('T', StringComparison.Ordinal))
        {
            patient.BirthDateElement!.Extension.Add(new Extension("http://hl7.org/fhir/StructureDefinition/patient-birthTime", new FhirDateTime(full)));
            ctx.Claim(pos, "Patient.birthDate.extension(patient-birthTime)", Ig);
        }
    }

    private static void County(MappingContext ctx, Patient patient, V2Segment pid)
    {
        var county = pid.Field(12).Rep(1).Comp(1);
        if (!county.IsPopulated) return;

        // IG: PID-12 → address.district if PID-11 has one repetition without XAD.9, or if PID-11 is not valued.
        var addresses = pid.Field(11).ValuedRepetitions.ToList();
        if (addresses.Count == 0)
        {
            if (V2Read.Take(ctx, county, "Patient.address.district", Ig) is { } d) patient.Address.Add(new Address { District = d });
        }
        else if (addresses.Count == 1 && !addresses[0].Comp(9).HasValue && patient.Address.Count == 1)
        {
            patient.Address[0].District = V2Read.Take(ctx, county, "Patient.address.district", Ig);
        }

        // Otherwise (several addresses, or XAD.9 already set) it is ambiguous which address the county belongs to: left Unmapped.
    }

    private static void MultipleBirth(MappingContext ctx, Patient patient, V2Segment pid)
    {
        var order = pid.Field(25).Rep(1).Comp(1);
        if (V2Read.Peek(pid.Field(25).Rep(1), 1) is { } n)
        {
            if (int.TryParse(n, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i))
            {
                patient.MultipleBirth = new Integer(i);
                V2Read.Take(ctx, order, "Patient.multipleBirthInteger", Ig);
                if (pid.Field(24).IsPopulated) ctx.Ignore(pid.Position.WithField(24), "IG: PID-24 is used only when PID-25 is not valued (birth order implies multiple birth)");
                return;
            }

            ctx.Warn(IssueCodes.BadNumber, V2Read.LeafPos(order), "PID-25 birth order is not a whole number");
        }

        if (YesNo(ctx, pid.Field(24).Rep(1).Comp(1), "Patient.multipleBirthBoolean") is { } b)
        {
            patient.MultipleBirth = new FhirBoolean(b);
        }
    }

    private static void Deceased(MappingContext ctx, Patient patient, V2Segment pid)
    {
        if (V2Read.TakeDateTime(ctx, pid.Field(29).Rep(1).Comp(1), "Patient.deceasedDateTime", Ig) is { } when)
        {
            patient.Deceased = new FhirDateTime(when);
            if (pid.Field(30).IsPopulated) ctx.Ignore(pid.Position.WithField(30), "IG: PID-30 is used only when PID-29 is not valued (a death date implies deceased)");
            return;
        }

        if (YesNo(ctx, pid.Field(30).Rep(1).Comp(1), "Patient.deceasedBoolean") is { } b)
        {
            patient.Deceased = new FhirBoolean(b);
        }
    }

    /// <summary>Y/N via IG ConceptMap table-hl70136-to-special-values.</summary>
    private static bool? YesNo(MappingContext ctx, V2Component c, string path)
    {
        var code = CodeConverter.TranslateCode(ctx, c, path, "table-hl70136-to-special-values", "http://terminology.hl7.org/CodeSystem/special-values");
        return code switch
        {
            "true" => true,
            "false" => false,
            _ => null,
        };
    }

    private static Identifier? DriverLicence(MappingContext ctx, V2Repetition dln)
    {
        const string ig = "datatype-dln-to-identifier";
        if (V2Read.Take(ctx, dln, 1, "Patient.identifier.value", ig) is not { } number) return null;

        var id = new Identifier { Value = number, Type = new CodeableConcept(CodingSystems.V2Table(203), "DL") };

        // DLN.2 issuing state → system, only if the site maps it to a URI (a bare state code is not a URI).
        if (V2Read.Peek(dln, 2) is { } state && ctx.Profile.IdentifierSystems.FirstOrDefault(r => r.NamespaceId == state && r.UniversalId is null) is { } rule)
        {
            id.System = rule.System;
            V2Read.Take(ctx, dln, 2, "Patient.identifier.system", ig);
        }

        if (V2Read.TakeDateTime(ctx, dln.Comp(3), "Patient.identifier.period.end", ig) is { } end) id.Period = new Period { End = end };
        return id;
    }

    private static void ComplexCodeExtension(MappingContext ctx, Patient patient, V2Repetition cwe, string extName, int table)
    {
        if (CodeConverter.ToCodeableConcept(ctx, cwe, $"Patient.extension({extName}).extension(code)", table) is { } cc)
        {
            var ext = new Extension { Url = "http://hl7.org/fhir/StructureDefinition/" + extName };
            ext.Extension.Add(new Extension("code", cc));
            patient.Extension.Add(ext);
        }
    }

    /// <summary>PID-18 → Account (IG PID[Account]: status "active", identifier from CX, subject = Patient).</summary>
    private static void Account(MappingContext ctx, V2Segment pid, OutputEntry patient)
    {
        var rep = pid.Field(18).Rep(1);
        if (IdentifierConverter.FromCx(ctx, rep, "Account.identifier") is not { } id) return;

        var account = new Account
        {
            Status = Hl7.Fhir.Model.Account.AccountStatus.Active, // IG assignment
            Identifier = [id],
            Subject = [patient.Reference()],
        };
        var plan = id.System is not null ? RequestPlan.ConditionalUpdate("Account", id.System, id.Value) : RequestPlan.Create("Account");
        ctx.Add(account, id.System is not null ? $"id|{id.System}|{id.Value}" : $"msg|{ctx.MessageKey}|account", plan);
    }
}

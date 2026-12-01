using Hl7.Fhir.Model;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Mapping.DataTypes;

namespace V2Fhir.Core.Tests.DataTypes;

public class CxTests
{
    [Fact]
    public void Cx_with_configured_namespace_gets_system_and_type()
    {
        var (ctx, cx) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (3, "MRN1^^^EXHOSP^MR^^20200101^20301231")), 3);
        var id = IdentifierConverter.FromCx(ctx, cx, "Patient.identifier")!;
        Assert.Equal("MRN1", id.Value);
        Assert.Equal("https://fhir.example-hospital.test/sid/mrn", id.System);
        Assert.Equal("MR", id.Type.Coding[0].Code);
        Assert.Equal("http://terminology.hl7.org/CodeSystem/v2-0203", id.Type.Coding[0].System);
        Assert.Equal("2020-01-01", id.Period.Start);
        Assert.Equal("2030-12-31", id.Period.End);
        Assert.True(ctx.Claimed("PID[1]-3[1].4.1"));
    }

    [Theory]
    [InlineData("X^^^&2.16.840.1.113883.19.5&ISO^MR", "urn:oid:2.16.840.1.113883.19.5")]
    [InlineData("X^^^&6a2f41a3-c54c-4dc4-a4e7-6b9b0e2c8f3e&UUID^MR", "urn:uuid:6a2f41a3-c54c-4dc4-a4e7-6b9b0e2c8f3e")]
    [InlineData("X^^^https://ids.example-hospital.test/mrn^MR", "https://ids.example-hospital.test/mrn")]
    public void Assigning_authority_resolves_to_uri_system(string cxText, string system)
    {
        var (ctx, cx) = TestContext.Field("PID|1||" + cxText, 3);
        Assert.Equal(system, IdentifierConverter.FromCx(ctx, cx, "Patient.identifier")!.System);
    }

    [Fact]
    public void Unresolvable_assigning_authority_becomes_assigner_organization_with_warning()
    {
        var (ctx, cx) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (3, "X^^^UNKNOWNHOSP^MR")), 3);
        var id = IdentifierConverter.FromCx(ctx, cx, "Patient.identifier")!;
        Assert.Null(id.System);
        Assert.StartsWith("urn:uuid:", id.Assigner.Reference, StringComparison.Ordinal);
        Assert.Contains(ctx.Issues, i => i.Code == IssueCodes.UnresolvedIdentifierSystem);
        Assert.Single(ctx.Entries, e => e.Resource is Organization);
    }

    [Fact]
    public void Cx_without_id_number_produces_nothing_and_claims_nothing()
    {
        var (ctx, cx) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (3, "^^^EXHOSP^MR")), 3);
        Assert.Null(IdentifierConverter.FromCx(ctx, cx, "Patient.identifier"));
        Assert.Empty(ctx.Claims);
    }

    [Fact]
    public void Unknown_identifier_type_is_not_claimed()
    {
        var (ctx, cx) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (3, "X^^^EXHOSP^ZZTOP")), 3);
        var id = IdentifierConverter.FromCx(ctx, cx, "Patient.identifier")!;
        Assert.Null(id.Type);
        Assert.False(ctx.Claimed("PID[1]-3[1].5.1"));
    }

    [Fact]
    public void Inverted_identifier_period_drops_end_with_error()
    {
        var (ctx, cx) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (3, "X^^^EXHOSP^MR^^20300101^20200101")), 3);
        var id = IdentifierConverter.FromCx(ctx, cx, "Patient.identifier")!;
        Assert.Equal("2030-01-01", id.Period.Start);
        Assert.Null(id.Period.End);
        Assert.Contains(ctx.Issues, i => i.Code == IssueCodes.InvertedPeriod);
        Assert.False(ctx.Claimed("PID[1]-3[1].8.1"));
    }
}

public class XpnTests
{
    [Fact]
    public void Full_name_maps_all_parts()
    {
        var (ctx, xpn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (5, "TESTFAMILY^ANNA^MARIE^JR^DR^MD^L")), 5);
        var n = Assert.Single(DemographicConverters.ToHumanNames(ctx, xpn, "Patient.name"));
        Assert.Equal("TESTFAMILY", n.Family);
        Assert.Equal(["ANNA", "MARIE"], n.Given);
        Assert.Equal(["DR"], n.Prefix);
        Assert.Equal(["JR", "MD"], n.Suffix);
        Assert.Equal(HumanName.NameUse.Official, n.Use);
    }

    [Fact]
    public void Middle_names_are_not_split()
    {
        var (ctx, xpn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (5, "FAM^MARY ANNE^ROSE LEE")), 5);
        Assert.Equal(["MARY ANNE", "ROSE LEE"], DemographicConverters.ToHumanNames(ctx, xpn, "Patient.name")[0].Given);
    }

    [Fact]
    public void Unmatched_name_type_leaves_use_empty_and_unclaimed()
    {
        var (ctx, xpn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (5, "FAM^G^^^^^B")), 5);
        Assert.Null(DemographicConverters.ToHumanNames(ctx, xpn, "Patient.name")[0].Use);
        Assert.False(ctx.Claimed("PID[1]-5[1].7.1"));
        Assert.Contains(ctx.Issues, i => i.Code == IssueCodes.UnmappedCode);
    }

    [Fact]
    public void Fn_subcomponents_beyond_surname_stay_unclaimed()
    {
        var (ctx, xpn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (5, "VAN&DER&BERG^PIET")), 5);
        Assert.Equal("VAN", DemographicConverters.ToHumanNames(ctx, xpn, "Patient.name")[0].Family);
        Assert.True(ctx.Claimed("PID[1]-5[1].1.1"));
        Assert.False(ctx.Claimed("PID[1]-5[1].1.2"));
    }

    [Fact]
    public void Nickname_component_becomes_second_name()
    {
        var (ctx, xpn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (5, "FAM^ROBERT^^^^^L^^^^^^^^BOB")), 5);
        var names = DemographicConverters.ToHumanNames(ctx, xpn, "Patient.name");
        Assert.Equal(2, names.Count);
        Assert.Equal(HumanName.NameUse.Nickname, names[1].Use);
        Assert.Equal(["BOB"], names[1].Given);
    }
}

public class XadTests
{
    [Fact]
    public void Address_maps_lines_city_state_zip_country_use_and_type()
    {
        var (ctx, xad) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (11, "1 MAIN ST&MAIN ST&1^APT 2^TOWN^MA^01000^USA^M^^COUNTYX")), 11);
        var a = DemographicConverters.ToAddress(ctx, xad, "Patient.address")!;
        Assert.Equal(["1 MAIN ST", "MAIN ST", "1", "APT 2"], a.Line);
        Assert.Equal("TOWN", a.City);
        Assert.Equal("MA", a.State);
        Assert.Equal("01000", a.PostalCode);
        Assert.Equal("USA", a.Country);
        Assert.Equal("COUNTYX", a.District);
        Assert.Equal(Address.AddressType.Postal, a.Type);
    }

    [Fact]
    public void Home_address_type_maps_to_use_home()
    {
        var (ctx, xad) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (11, "1 MAIN ST^^TOWN^^^^H")), 11);
        Assert.Equal(Address.AddressUse.Home, DemographicConverters.ToAddress(ctx, xad, "Patient.address")!.Use);
    }

    [Fact]
    public void Empty_address_returns_null() =>
        Assert.Null(DemographicConverters.ToAddress(TestContext.Field(TestContext.Seg("PID", (1, "1"), (11, "")), 11).Ctx, TestContext.Field(TestContext.Seg("PID", (1, "1"), (11, "")), 11).Rep, "Patient.address"));
}

public class XtnTests
{
    [Fact]
    public void Structured_phone_builds_value_and_value_extensions()
    {
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (13, "^PRN^PH^^1^413^5550100^22")), 13);
        var cp = DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", null)!;
        Assert.Equal(ContactPoint.ContactPointSystem.Phone, cp.System);
        Assert.Equal(ContactPoint.ContactPointUse.Home, cp.Use);
        Assert.Equal("+1 413 5550100 X22", cp.Value);
        Assert.Equal(4, cp.ValueElement.Extension.Count); // country, area, local, extension: on ContactPoint.value (MD-024)
        Assert.Empty(cp.Extension);
    }

    [Fact]
    public void Email_uses_xtn4()
    {
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (13, "^NET^Internet^a.test@example.org")), 13);
        var cp = DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", null)!;
        Assert.Equal(ContactPoint.ContactPointSystem.Email, cp.System);
        Assert.Equal("a.test@example.org", cp.Value);
    }

    [Fact]
    public void Cellular_phone_gets_system_phone_and_use_mobile()
    {
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (13, "^^CP^^^617^5550112")), 13);
        var cp = DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", null)!;
        Assert.Equal(ContactPoint.ContactPointSystem.Phone, cp.System);
        Assert.Equal(ContactPoint.ContactPointUse.Mobile, cp.Use);
    }

    [Fact]
    public void Default_use_applies_only_when_xtn2_is_empty()
    {
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (14, "^^PH^^^413^5550199")), 14);
        Assert.Equal(ContactPoint.ContactPointUse.Work, DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", ContactPoint.ContactPointUse.Work)!.Use);
    }

    [Fact]
    public void Unformatted_xtn1_without_equipment_type_is_not_emitted_without_site_default()
    {
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (13, "(413)555-0100")), 13);
        Assert.Null(DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", null));
        Assert.Empty(ctx.Claims);
        Assert.Contains(ctx.Issues, i => i.Code == IssueCodes.RequiredSourceMissing);
    }

    [Fact]
    public void Unformatted_xtn1_uses_site_default_system_when_configured()
    {
        var profile = TestContext.Profile(p => p with { DefaultTelecomSystem = "phone" });
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (13, "(413)555-0100")), 13, profile);
        var cp = DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", null)!;
        Assert.Equal("(413)555-0100", cp.Value);
        Assert.Equal(ContactPoint.ContactPointSystem.Phone, cp.System);
    }

    [Fact]
    public void Xtn1_is_ignored_with_reason_when_structured_number_present()
    {
        var (ctx, xtn) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (13, "(413)555-0100^PRN^PH^^^413^5550100")), 13);
        DemographicConverters.ToContactPoint(ctx, xtn, "Patient.telecom", null);
        Assert.Contains(ctx.Claims, c => c.Position.ToString() == "PID[1]-13[1].1.1" && c.IgnoreReason is not null);
    }
}

public class CweTests
{
    [Fact]
    public void Cwe_with_vocabulary_map_puts_translated_coding_first_and_keeps_original()
    {
        var (ctx, cwe) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (16, "M^Married^HL70002")), 16);
        var cc = CodeConverter.ToCodeableConcept(ctx, cwe, "Patient.maritalStatus", 2, "table-hl70002-to-v3-maritalstatus")!;
        Assert.Equal(2, cc.Coding.Count);
        Assert.Equal("http://terminology.hl7.org/CodeSystem/v3-MaritalStatus", cc.Coding[0].System);
        Assert.Equal("M", cc.Coding[0].Code);
        Assert.Equal("http://terminology.hl7.org/CodeSystem/v2-0002", cc.Coding[1].System);
        // MD-028: sender text is not asserted as the code system's display; it is kept as originalText on the coding.
        Assert.Null(cc.Coding[1].Display);
        Assert.Equal("Married", cc.Coding[1].GetStringExtension(CodeConverter.OriginalTextUrl));
    }

    [Fact]
    public void Alternate_coding_and_text_are_kept()
    {
        var (ctx, cwe) = TestContext.Field(TestContext.Seg("PV1", (1, "1"), (14, "7^ER^HL70023^ERX^Emergency^99LOCAL^^^Came via ER")), 14);
        var cc = CodeConverter.ToCodeableConcept(ctx, cwe, "Encounter.hospitalization.admitSource", 23)!;
        Assert.Equal(2, cc.Coding.Count);
        Assert.Equal("Came via ER", cc.Text);
    }

    [Fact]
    public void User_defined_table_without_tho_code_system_gets_no_system()
    {
        var (ctx, cwe) = TestContext.Field(TestContext.Seg("PV1", (1, "1"), (14, "7")), 14);
        var cc = CodeConverter.ToCodeableConcept(ctx, cwe, "Encounter.hospitalization.admitSource", 23)!;
        Assert.Null(cc.Coding[0].System);
        Assert.Contains(ctx.Issues, i => i.Code == IssueCodes.UnknownCodingSystem);
    }

    [Fact]
    public void Code_absent_from_tho_table_is_written_without_system_and_system_unclaimed()
    {
        var (ctx, cwe) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (16, "Q^Quantum^HL70002")), 16);
        var cc = CodeConverter.ToCodeableConcept(ctx, cwe, "Patient.maritalStatus", 2, "table-hl70002-to-v3-maritalstatus")!;
        Assert.All(cc.Coding, c => Assert.Null(c.System));
        Assert.False(ctx.Claimed("PID[1]-16[1].3.1"));
    }

    [Fact]
    public void Site_coding_system_resolves_local_names()
    {
        var profile = TestContext.Profile(p => p with { CodingSystems = new Dictionary<string, string> { ["99EXSVC"] = "https://fhir.example-hospital.test/cs/svc" } });
        var (ctx, cwe) = TestContext.Field(TestContext.Seg("PV1", (1, "1"), (10, "CARD^Cardiology^99EXSVC")), 10, profile);
        Assert.Equal("https://fhir.example-hospital.test/cs/svc", CodeConverter.ToCoding(ctx, cwe, "x")!.System);
    }

    [Theory]
    [InlineData("F", AdministrativeGender.Female)]
    [InlineData("M", AdministrativeGender.Male)]
    [InlineData("O", AdministrativeGender.Other)]
    [InlineData("U", AdministrativeGender.Unknown)]
    [InlineData("A", AdministrativeGender.Other)]
    [InlineData("N", AdministrativeGender.Other)]
    public void Administrative_sex_uses_ig_concept_map(string v2, AdministrativeGender fhir)
    {
        var (ctx, f) = TestContext.Field("PID|1|||||||" + v2, 8);
        Assert.Equal(fhir, CodeConverter.ToEnum<AdministrativeGender>(ctx, f.Comp(1), "Patient.gender", "table-hl70001-to-administrative-gender", "http://hl7.org/fhir/administrative-gender"));
    }

    [Fact]
    public void Unknown_sex_code_is_not_guessed()
    {
        var (ctx, f) = TestContext.Field(TestContext.Seg("PID", (1, "1"), (8, "X")), 8);
        Assert.Null(CodeConverter.ToEnum<AdministrativeGender>(ctx, f.Comp(1), "Patient.gender", "table-hl70001-to-administrative-gender", "http://hl7.org/fhir/administrative-gender"));
        Assert.Empty(ctx.Claims);
    }
}

public class EntityTests
{
    [Fact]
    public void Xcn_with_system_is_conditionally_created_and_deduplicated()
    {
        var (ctx, xcn) = TestContext.Field(TestContext.Seg("PV1", (1, "1"), (7, "EXDOC1^DOC^ANN^^^DR^^^EXDOC")), 7, mode: OutputMode.Transaction);
        var a = EntityConverters.ToPractitioner(ctx, xcn, "p")!;
        var b = EntityConverters.ToPractitioner(ctx, xcn, "p")!;
        Assert.Same(a, b);
        Assert.Equal(Bundle.HTTPVerb.POST, a.Plan.Method);
        Assert.Equal("identifier=https%3A%2F%2Ffhir.example-hospital.test%2Fsid%2Fstaff-id%7CEXDOC1", a.Plan.IfNoneExist);
        var p = (Practitioner)a.Resource;
        Assert.Equal("DOC", p.Name[0].Family);
        Assert.Equal(["DR"], p.Name[0].Prefix);
    }

    [Fact]
    public void Pl_builds_partOf_chain_from_bed_to_facility()
    {
        var (ctx, pl) = TestContext.Field(TestContext.Seg("PV1", (1, "1"), (2, "I"), (3, "4WEST^401^A^EXFAC^^^MAIN^4")), 3);
        var bed = EntityConverters.ToLocation(ctx, pl, "Encounter.location")!;
        var locs = ctx.Entries.Select(e => (Location)e.Resource).ToList();
        Assert.Equal(6, locs.Count);
        Assert.Equal("bd", ((Location)bed.Resource).PhysicalType.Coding[0].Code);
        Assert.Equal(["si", "bu", null, "lvl", "ro", "bd"], locs.Select(l => l.PhysicalType?.Coding[0].Code));

        // Each location is partOf the previous (more general) one.
        for (var i = 1; i < locs.Count; i++)
        {
            Assert.Equal(ctx.Entries[i - 1].FullUrl, locs[i].PartOf.Reference);
        }
    }

    [Fact]
    public void Same_bed_in_different_rooms_are_different_locations()
    {
        var (ctx, pl) = TestContext.Field(TestContext.Seg("PV1", (1, "1"), (2, "I"), (3, "4WEST^401^A~4WEST^402^A")), 3);
        var a = EntityConverters.ToLocation(ctx, pl, "x")!;
        var b = EntityConverters.ToLocation(ctx, ctx.Message.Segments[1].Field(3).Rep(2), "x")!;
        Assert.NotEqual(a.FullUrl, b.FullUrl);
    }
}

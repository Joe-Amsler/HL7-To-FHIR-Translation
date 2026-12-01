using V2Fhir.Core.Config;
using V2Fhir.Core.Identity;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Parsing;
using V2Fhir.Core.Report;
using V2Fhir.Core.Terminology;

namespace V2Fhir.Core.Tests;

public class IdentityTests
{
    [Fact]
    public void UuidV5_matches_rfc9562_test_vector()
    {
        // RFC 9562 Appendix A.4: DNS namespace, "www.example.com".
        var ns = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        Assert.Equal(Guid.Parse("2ed6657d-e927-568b-95e1-2665a8aea6a2"), ResourceIdFactory.UuidV5(ns, "www.example.com"));
    }

    [Fact]
    public void Ids_are_stable_and_type_scoped()
    {
        var f = new ResourceIdFactory(Guid.Parse("6f1c7e1a-2b7d-4c39-9d63-0e8a7f4b5c21"));
        Assert.Equal(f.Create("Patient", "k"), f.Create("Patient", "k"));
        Assert.NotEqual(f.Create("Patient", "k"), f.Create("Encounter", "k"));
    }

    [Fact]
    public void Conditional_urls_escape_system_and_value()
    {
        var plan = RequestPlan.ConditionalUpdate("Patient", "https://x.test/sid", "A|B&C");
        Assert.Equal("Patient?identifier=https%3A%2F%2Fx.test%2Fsid%7CA%7CB%26C", plan.Url);
    }
}

public class TerminologyTests
{
    private static readonly ConceptMapRegistry Maps = ConceptMapRegistry.LoadEmbedded();

    [Theory]
    [InlineData("E", "EMER")]
    [InlineData("I", "IMP")]
    [InlineData("O", "AMB")]
    [InlineData("P", "PRENC")]
    public void Patient_class_maps_to_actcode(string v2, string fhir) =>
        Assert.Equal(fhir, Maps.Translate("table-hl70004-to-v3-actcode", v2).First!.Code);

    [Fact]
    public void Unmatched_rows_are_distinguished_from_missing_codes()
    {
        Assert.Equal(MapOutcome.Unmatched, Maps.Translate("table-hl70200-to-name-use", "B").Outcome);
        Assert.Equal(MapOutcome.NotInMap, Maps.Translate("table-hl70200-to-name-use", "NOPE").Outcome);
    }

    [Fact]
    public void Site_override_may_add_but_not_silently_replace()
    {
        var add = ConceptMapRegistry.LoadEmbedded([new CodeMapOverride { ConceptMap = "table-hl70001-to-administrative-gender", Code = "X", TargetCode = "other", TargetSystem = "http://hl7.org/fhir/administrative-gender", Reason = "site code" }]);
        Assert.Equal("other", add.Translate("table-hl70001-to-administrative-gender", "X").First!.Code);

        Assert.Throws<SiteProfileException>(() => ConceptMapRegistry.LoadEmbedded(
            [new CodeMapOverride { ConceptMap = "table-hl70001-to-administrative-gender", Code = "F", TargetCode = "male", TargetSystem = "http://hl7.org/fhir/administrative-gender", Reason = "bad" }]));
    }

    [Theory]
    [InlineData("HL70001", "http://terminology.hl7.org/CodeSystem/v2-0001")]
    [InlineData("LN", "http://loinc.org")]
    [InlineData("HL70296", null)] // user-defined table: no THO code system
    [InlineData("99ZZZ", null)]
    public void Coding_system_names_resolve_only_to_real_systems(string name, string? uri) =>
        Assert.Equal(uri, new CodingSystems(new Dictionary<string, string>()).Resolve(name));

    [Fact]
    public void Tho_code_check_knows_table_contents()
    {
        Assert.True(CodingSystems.V2CodeExists("http://terminology.hl7.org/CodeSystem/v2-0002", "M"));
        Assert.False(CodingSystems.V2CodeExists("http://terminology.hl7.org/CodeSystem/v2-0002", "Q"));
        Assert.Null(CodingSystems.V2CodeExists("http://loinc.org", "1234-5"));
    }
}

public class SiteProfileTests
{
    [Fact]
    public void Example_profile_is_valid() =>
        Assert.NotNull(SiteProfile.Load(Path.Combine(RepoRoot(), "config", "example.site-profile.json")));

    [Theory]
    [InlineData("\"idNamespace\": \"00000000-0000-0000-0000-000000000000\"", "idNamespace")]
    [InlineData("\"defaultTimeZone\": \"Mars/Olympus\"", "defaultTimeZone")]
    [InlineData("\"messageControlIdSystem\": \"not a uri\"", "messageControlIdSystem")]
    [InlineData("\"unknownSetting\": 1", "schema")]
    public void Invalid_profiles_are_rejected_with_reason(string patch, string expected)
    {
        var json = $$"""
        {
          "idNamespace": "6f1c7e1a-2b7d-4c39-9d63-0e8a7f4b5c21",
          "messageControlIdSystem": "https://x.test/sid",
          "transformer": { "name": "t" },
          {{patch}}
        }
        """;
        var ex = Assert.Throws<SiteProfileException>(() => SiteProfile.Parse(json));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    internal static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "V2Fhir.slnx"))) d = d.Parent;
        return d!.FullName;
    }
}

public class ReportTests
{
    [Fact]
    public void Positions_round_trip_through_text()
    {
        foreach (var p in new[] { new V2Position("PID", 1), new V2Position("PID", 1, 3), new V2Position("PID", 2, 3, 2, 4, 1) })
        {
            Assert.Equal(p, PositionParser.Parse(p.ToString()));
        }
    }

    [Fact]
    public void Field_claim_covers_all_leaves_below_it()
    {
        var field = new V2Position("PID", 1, 3);
        Assert.True(field.Covers(new V2Position("PID", 1, 3, 2, 4, 1)));
        Assert.False(field.Covers(new V2Position("PID", 1, 4, 1, 1, 1)));
        Assert.False(field.Covers(new V2Position("PID", 2, 3, 1, 1, 1)));
    }

    [Fact]
    public void Completeness_pass_reports_every_populated_leaf()
    {
        var (ctx, _) = TestContext.Field("PID|1||A^^^EXHOSP^MR||\"\"", 3);
        ctx.Claim(new V2Position("PID", 1, 3, 1, 1, 1), "Patient.identifier.value", "x");
        ctx.Claim(new V2Position("PID", 1, 5, 1, 1, 1), "Patient.name", "x");
        ctx.Ignore(new V2Position("PID", 1, 1), "set id");
        var entries = CompletenessPass.Run(ctx.Message, ctx.Claims, new HashSet<string> { "MSH", "PID" }, ctx.Profile)
            .Where(e => e.Position.StartsWith("PID", StringComparison.Ordinal)).ToDictionary(e => e.Position);

        Assert.Equal(FieldStatus.Ignored, entries["PID[1]-1[1].1.1"].Status);
        Assert.Equal(FieldStatus.Mapped, entries["PID[1]-3[1].1.1"].Status);
        Assert.Equal(FieldStatus.Unmapped, entries["PID[1]-3[1].4.1"].Status);
        Assert.Equal(FieldStatus.Unmapped, entries["PID[1]-3[1].5.1"].Status);
        Assert.Equal(FieldStatus.ExplicitNull, entries["PID[1]-5[1].1.1"].Status);
        Assert.Equal("CX", entries["PID[1]-3[1].4.1"].DataType);
    }

    [Fact]
    public void Inverted_detects_only_certain_inversions()
    {
        Assert.True(V2Read.Inverted("2026-01-15T08:00:00-05:00", "2026-01-14T08:00:00-05:00"));
        Assert.False(V2Read.Inverted("2026-01-15T08:00:00-05:00", "2026-01-15")); // same day: possibly valid
        Assert.True(V2Read.Inverted("2026-01-15", "2025"));
        Assert.False(V2Read.Inverted("2026-01-15T23:30:00-05:00", "2026-01-16T05:00:00+00:00")); // 04:30Z → 05:00Z
        Assert.True(V2Read.Inverted("2026-01-15T23:30:00-05:00", "2026-01-16T04:00:00+00:00"));  // 04:30Z → 04:00Z
    }
}

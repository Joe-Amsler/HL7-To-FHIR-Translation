using V2Fhir.Core.Config;
using V2Fhir.Core.Identity;
using V2Fhir.Core.Mapping;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Tests;

/// <summary>Builds a MappingContext over a one-segment snippet for converter unit tests.</summary>
internal static class TestContext
{
    public static SiteProfile Profile(Func<SiteProfile, SiteProfile>? tweak = null)
    {
        var p = new SiteProfile
        {
            IdNamespace = Guid.Parse("6f1c7e1a-2b7d-4c39-9d63-0e8a7f4b5c21"),
            DefaultTimeZone = "America/New_York",
            MessageControlIdSystem = "https://fhir.example-hospital.test/sid/v2-message-control-id",
            Transformer = new TransformerInfo { Name = "v2fhir-test" },
            IdentifierSystems =
            [
                new IdentifierSystemRule { NamespaceId = "EXHOSP", System = "https://fhir.example-hospital.test/sid/mrn" },
                new IdentifierSystemRule { NamespaceId = "EXDOC", System = "https://fhir.example-hospital.test/sid/staff-id" },
            ],
        };
        return tweak is null ? p : tweak(p);
    }

    /// <summary>Parses "MSH...\rSEG|..." and returns a context plus the first repetition of SEG-field.</summary>
    public static (MappingContext Ctx, V2Repetition Rep) Field(string segment, int field, SiteProfile? profile = null, OutputMode mode = OutputMode.Message)
    {
        var text = "MSH|^~\\&|EXADT|EXFAC|||20260115083000-0500||ADT^A01|C1|P|2.5.1\r" + segment;
        var msg = V2Parser.Parse(text).Message;
        var p = profile ?? Profile();
        var ctx = new MappingContext(msg, p, MappingServices.FromProfile(p), mode, new FixedClock(DateTimeOffset.UnixEpoch));
        return (ctx, msg.Segments[1].Field(field).Rep(1));
    }

    /// <summary>Builds a segment from (field number, value) pairs so tests never hand-count delimiters.</summary>
    public static string Seg(string name, params (int Field, string Value)[] fields)
    {
        var max = fields.Max(f => f.Field);
        var vals = Enumerable.Range(1, max).Select(i => fields.FirstOrDefault(f => f.Field == i).Value ?? string.Empty);
        return name + "|" + string.Join('|', vals);
    }

    public static V2Segment Segment(MappingContext ctx) => ctx.Message.Segments[1];

    public static bool Claimed(this MappingContext ctx, string position) =>
        ctx.Claims.Any(c => c.Position.ToString() == position && c.FhirPath is not null);
}

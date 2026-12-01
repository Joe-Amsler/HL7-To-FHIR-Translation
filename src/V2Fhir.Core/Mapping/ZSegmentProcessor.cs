using Hl7.Fhir.Model;
using V2Fhir.Core.Config;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Core.Mapping;

/// <summary>
/// Applies the site's Z-segment rules after the message mapper has run. Z-segments are site-defined, so this
/// is entirely configuration-driven; a Z field without a rule stays Unmapped in the report.
/// </summary>
public static class ZSegmentProcessor
{
    public static void Apply(MappingContext ctx)
    {
        foreach (var seg in ctx.Message.Segments.Where(s => s.IsZSegment))
        {
            var rule = ctx.Profile.ZSegments.FirstOrDefault(r => r.Segment == seg.Name);
            if (rule is null)
            {
                continue;
            }

            foreach (var f in rule.Fields)
            {
                var field = seg.Field(f.Field);
                if (!field.IsPopulated)
                {
                    continue;
                }

                if (f.Action == ZFieldAction.Ignore)
                {
                    ctx.Ignore(field.Position, "site configuration: " + f.Reason);
                    continue;
                }

                var target = Target(ctx, f.Target!.Value);
                if (target is null)
                {
                    ctx.Warn(IssueCodes.RequiredSourceMissing, field.Position, $"Z-segment rule targets {f.Target} but the message produced none; field left unmapped");
                    continue;
                }

                // Each repetition's first component becomes one extension; other components stay Unmapped.
                foreach (var rep in field.Repetitions)
                {
                    var comp = rep.Comp(1);
                    var text = V2Read.Take(ctx, comp, $"{target.TypeName}.extension({f.Url})", "site-config:zSegments");
                    if (text is null)
                    {
                        continue;
                    }

                    DataType value = f.ValueType switch
                    {
                        "code" => new Code(text),
                        _ => new FhirString(text),
                    };
                    ((DomainResource)target).Extension.Add(new Extension(f.Url!, value));
                }
            }
        }
    }

    private static Resource? Target(MappingContext ctx, ZTarget target) => target switch
    {
        ZTarget.Patient => ctx.First<Patient>()?.Resource,
        ZTarget.Encounter => ctx.First<Encounter>()?.Resource,
        ZTarget.MessageHeader => ctx.First<MessageHeader>()?.Resource,
        _ => null,
    };
}

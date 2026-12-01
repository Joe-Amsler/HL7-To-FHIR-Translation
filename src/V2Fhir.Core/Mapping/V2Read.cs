using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Mapping;

/// <summary>Helpers that read a value <i>and</i> record the claim, so mapping and reporting cannot drift apart.</summary>
public static class V2Read
{
    /// <summary>Leaf position of a primitive component (its first subcomponent).</summary>
    public static V2Position LeafPos(V2Component c) => c.Position.Subcomponent == 0 ? c.Position.WithSubcomponent(1) : c.Position;

    /// <summary>
    /// Returns the trimmed text of a primitive component and claims it.
    /// An explicit null is claimed (reported as ExplicitNull) and returns null. Absent returns null without a claim.
    /// </summary>
    public static string? Take(MappingContext ctx, V2Component c, string fhirPath, string igMap)
    {
        var v = c.Value;
        if (v.IsExplicitNull)
        {
            ctx.Claim(LeafPos(c), fhirPath, igMap);
            return null;
        }

        if (!v.HasValue)
        {
            return null;
        }

        ctx.Claim(LeafPos(c), fhirPath, igMap);
        return v.Text!.Trim();
    }

    public static string? Take(MappingContext ctx, V2Repetition r, int component, string fhirPath, string igMap) =>
        Take(ctx, r.Comp(component), fhirPath, igMap);

    /// <summary>Peek at a component's text without claiming it (for conditions).</summary>
    public static string? Peek(V2Repetition r, int component) => r.Comp(component).Value.Text?.Trim();

    public static bool Valued(V2Repetition r, int component) => r.Comp(component).HasValue;

    /// <summary>Reads a DTM component as FHIR dateTime, claiming it only if conversion produced something.</summary>
    public static string? TakeDateTime(MappingContext ctx, V2Component c, string fhirPath, string igMap)
    {
        if (c.Value.IsExplicitNull)
        {
            ctx.Claim(LeafPos(c), fhirPath, igMap);
            return null;
        }

        var dt = V2Fhir.Core.DataTypes.TemporalConverter.Read(c.Value, LeafPos(c), ctx.Issues);
        if (dt is null)
        {
            return null; // bad value: already reported, stays Unmapped
        }

        var s = ctx.Time.ToDateTime(dt, LeafPos(c), ctx.Issues);
        if (s is not null)
        {
            ctx.Claim(LeafPos(c), fhirPath, igMap);
        }

        return s;
    }

    public static string? TakeInstant(MappingContext ctx, V2Component c, string fhirPath, string igMap)
    {
        if (c.Value.IsExplicitNull)
        {
            ctx.Claim(LeafPos(c), fhirPath, igMap);
            return null;
        }

        var dt = V2Fhir.Core.DataTypes.TemporalConverter.Read(c.Value, LeafPos(c), ctx.Issues);
        if (dt is null)
        {
            return null;
        }

        var s = ctx.Time.ToInstant(dt, LeafPos(c), ctx.Issues);
        if (s is not null)
        {
            ctx.Claim(LeafPos(c), fhirPath, igMap);
        }

        return s;
    }

    /// <summary>Reports a required FHIR element that has no source value.</summary>
    public static void RequiredMissing(MappingContext ctx, V2Position pos, string fhirPath, string action) =>
        ctx.Warn(IssueCodes.RequiredSourceMissing, pos, $"{fhirPath} is required but the source is empty; {action}");
}

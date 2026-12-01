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

    /// <summary>
    /// Builds a Period from two DTM components. FHIR per-1 requires start &lt;= end; if the sender's end is before its
    /// start, the end is not mapped (left Unmapped) and an error is reported, rather than emitting an invalid Period.
    /// </summary>
    public static Hl7.Fhir.Model.Period? Period(MappingContext ctx, V2Component startC, V2Component endC, string path, string igMap)
    {
        var start = TakeDateTime(ctx, startC, $"{path}.start", igMap);
        var mark = ctx.Mark();
        var end = TakeDateTime(ctx, endC, $"{path}.end", igMap);
        if (start is not null && end is not null && Inverted(start, end))
        {
            ctx.Rollback(mark);
            ctx.Error(IssueCodes.InvertedPeriod, LeafPos(endC), $"{path}: end is before start (FHIR per-1); end not mapped");
            end = null;
        }

        return start is null && end is null ? null : new Hl7.Fhir.Model.Period { Start = start, End = end };
    }

    /// <summary>True when the latest instant <paramref name="end"/> can denote is before the earliest <paramref name="start"/> can.</summary>
    internal static bool Inverted(string start, string end) => Bounds(end).Latest < Bounds(start).Earliest;

    private static (DateTimeOffset Earliest, DateTimeOffset Latest) Bounds(string fhir)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (fhir.Contains('T', StringComparison.Ordinal))
        {
            var exact = DateTimeOffset.Parse(fhir, inv);
            return (exact, exact);
        }

        // Partial dates have no zone: widen by the extreme offsets (+14:00 / -12:00) so we only flag certain inversions.
        var parts = fhir.Split('-');
        var y = int.Parse(parts[0], inv);
        var first = new DateTime(y, parts.Length > 1 ? int.Parse(parts[1], inv) : 1, parts.Length > 2 ? int.Parse(parts[2], inv) : 1, 0, 0, 0, DateTimeKind.Unspecified);
        var last = parts.Length > 2 ? first.AddDays(1) : parts.Length > 1 ? first.AddMonths(1) : first.AddYears(1);
        return (new DateTimeOffset(first, TimeSpan.FromHours(14)), new DateTimeOffset(last, TimeSpan.FromHours(-12)));
    }

    /// <summary>Reports a required FHIR element that has no source value.</summary>
    public static void RequiredMissing(MappingContext ctx, V2Position pos, string fhirPath, string action) =>
        ctx.Warn(IssueCodes.RequiredSourceMissing, pos, $"{fhirPath} is required but the source is empty; {action}");
}

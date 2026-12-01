using System.Globalization;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.DataTypes;

/// <summary>
/// Converts v2 DTM to FHIR date / dateTime / instant.
/// <list type="bullet">
/// <item>FHIR dateTime with a time SHALL have a zone offset. Order: the DTM's own offset, else the configured
/// site time zone (DST-aware), else the time is dropped and only the date is kept, with a warning (MD-005).</item>
/// <item>FHIR requires seconds when a time is present; the FHIR spec allows zero-filling them (MD-006).</item>
/// <item>Precision is preserved; a year-only DTM stays a year-only dateTime.</item>
/// </list>
/// IG: http://hl7.org/fhir/uv/v2mappings/STU1/ConceptMap-datatype-dtm-to-datetime.html
/// </summary>
public sealed class TemporalConverter(TimeZoneInfo? siteZone)
{
    private const string Stage = "datatype";

    public TimeZoneInfo? SiteZone { get; } = siteZone;

    /// <summary>Parses the leaf and reports a bad value. Returns null when absent, explicit-null or invalid.</summary>
    public static V2DateTime? Read(V2Value value, V2Position pos, ICollection<Issue> issues)
    {
        if (!value.HasValue)
        {
            return null;
        }

        var v = V2DateTime.TryParse(value.Text);
        if (v is null)
        {
            issues.Add(Issue.Error(IssueCodes.BadDateTime, Stage, pos, "value is not a valid HL7 DTM (YYYY[MM[DD[HH[MM[SS[.S..]]]]]][+/-ZZZZ])"));
        }

        return v;
    }

    public static string ToDate(V2DateTime v) => v.ToFhirDate();

    public string? ToDateTime(V2DateTime v, V2Position pos, ICollection<Issue> issues)
    {
        if (!v.HasTime)
        {
            return v.ToFhirDate();
        }

        var offset = ResolveOffset(v, pos, issues, out var fatal);
        if (offset is null)
        {
            if (!fatal)
            {
                issues.Add(Issue.Warning(IssueCodes.MissingTimeZone, Stage, pos,
                    "time has no offset and no site time zone is configured; only the date was kept (MD-005)"));
            }

            return v.ToFhirDate();
        }

        return Format(v, offset.Value, pos, issues);
    }

    /// <summary>FHIR instant: needs a full time and an offset. Returns null (with an issue) if that is not possible.</summary>
    public string? ToInstant(V2DateTime v, V2Position pos, ICollection<Issue> issues)
    {
        if (!v.HasTime)
        {
            issues.Add(Issue.Warning(IssueCodes.PrecisionTooLow, Stage, pos, "FHIR instant needs a time; the value has date precision only"));
            return null;
        }

        var offset = ResolveOffset(v, pos, issues, out var fatal);
        if (offset is null)
        {
            if (!fatal)
            {
                issues.Add(Issue.Error(IssueCodes.MissingTimeZone, Stage, pos,
                    "FHIR instant needs an offset; the value has none and no site time zone is configured"));
            }

            return null;
        }

        return Format(v, offset.Value, pos, issues);
    }

    private TimeSpan? ResolveOffset(V2DateTime v, V2Position pos, ICollection<Issue> issues, out bool fatal)
    {
        fatal = false;
        if (v.Offset is { } own)
        {
            return own;
        }

        if (SiteZone is null)
        {
            return null;
        }

        var local = v.LocalDateTime;
        if (SiteZone.IsInvalidTime(local))
        {
            fatal = true;
            issues.Add(Issue.Error(IssueCodes.InvalidLocalTime, Stage, pos,
                "local time does not exist in the site time zone (daylight-saving gap); time not converted"));
            return null;
        }

        if (SiteZone.IsAmbiguousTime(local))
        {
            var offsets = SiteZone.GetAmbiguousTimeOffsets(local);
            issues.Add(Issue.Warning(IssueCodes.AmbiguousLocalTime, Stage, pos,
                "local time is ambiguous in the site time zone (daylight-saving overlap); the earlier (daylight) offset was used (MD-005)"));
            return offsets.Max();
        }

        issues.Add(Issue.Info(IssueCodes.SiteTimeZoneApplied, Stage, pos, "no offset in value; configured site time zone applied"));
        return SiteZone.GetUtcOffset(local);
    }

    private static string Format(V2DateTime v, TimeSpan offset, V2Position pos, ICollection<Issue> issues)
    {
        if (v.Second is null)
        {
            issues.Add(Issue.Info(IssueCodes.SecondsZeroFilled, Stage, pos, "seconds zero-filled as allowed by FHIR (MD-006)"));
        }

        var sign = offset < TimeSpan.Zero ? '-' : '+';
        var abs = offset.Duration();
        var fraction = v.Fraction is null ? string.Empty : "." + v.Fraction;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{v.Year:D4}-{v.Month:D2}-{v.Day:D2}T{v.Hour:D2}:{v.Minute ?? 0:D2}:{v.Second ?? 0:D2}{fraction}{sign}{abs.Hours:D2}:{abs.Minutes:D2}");
    }
}

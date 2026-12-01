using System.Globalization;
using System.Text.RegularExpressions;

namespace V2Fhir.Core.DataTypes;

public enum DateTimePrecision
{
    Year,
    Month,
    Day,
    Hour,
    Minute,
    Second,
    FractionalSecond,
}

/// <summary>
/// An HL7 v2 DTM/DT value: <c>YYYY[MM[DD[HH[MM[SS[.S[S[S[S]]]]]]]]][+/-ZZZZ]</c>, kept at its original precision,
/// with the offset only if the sender sent one.
/// </summary>
public sealed partial record V2DateTime(
    int Year,
    int? Month,
    int? Day,
    int? Hour,
    int? Minute,
    int? Second,
    string? Fraction,
    TimeSpan? Offset)
{
    // HL7 v2.5+: up to 4 fractional digits; we accept more (some senders send 6) and keep them all.
    [GeneratedRegex(@"^(?<y>\d{4})(?<mo>\d{2})?(?<d>\d{2})?(?<h>\d{2})?(?<mi>\d{2})?(?<s>\d{2})?(?:\.(?<f>\d{1,9}))?(?<tz>[+-]\d{4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public DateTimePrecision Precision =>
        Fraction is not null ? DateTimePrecision.FractionalSecond
        : Second is not null ? DateTimePrecision.Second
        : Minute is not null ? DateTimePrecision.Minute
        : Hour is not null ? DateTimePrecision.Hour
        : Day is not null ? DateTimePrecision.Day
        : Month is not null ? DateTimePrecision.Month
        : DateTimePrecision.Year;

    public bool HasTime => Hour is not null;

    /// <summary>Parses a DTM/DT. Returns null (never throws) when the text is not a valid date/time.</summary>
    public static V2DateTime? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var m = Pattern().Match(text.Trim());
        if (!m.Success)
        {
            return null;
        }

        int? Opt(string g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : null;

        // Fractions are only meaningful with seconds; an offset on a date-only value is allowed by v2 and kept.
        if (m.Groups["f"].Success && !m.Groups["s"].Success)
        {
            return null;
        }

        TimeSpan? offset = null;
        if (m.Groups["tz"].Success)
        {
            var tz = m.Groups["tz"].Value;
            var hh = int.Parse(tz.AsSpan(1, 2), CultureInfo.InvariantCulture);
            var mm = int.Parse(tz.AsSpan(3, 2), CultureInfo.InvariantCulture);
            if (hh > 14 || mm > 59)
            {
                return null;
            }

            offset = new TimeSpan(hh, mm, 0) * (tz[0] == '-' ? -1 : 1);
        }

        var v = new V2DateTime(
            int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture),
            Opt("mo"),
            Opt("d"),
            Opt("h"),
            Opt("mi"),
            Opt("s"),
            m.Groups["f"].Success ? m.Groups["f"].Value : null,
            offset);

        return v.IsCalendarValid() ? v : null;
    }

    private bool IsCalendarValid()
    {
        if (Year < 1 || Month is < 1 or > 12 || Hour is > 23 || Minute is > 59 || Second is > 59)
        {
            return false;
        }

        return Day is null || (Month is { } mo && Day >= 1 && Day <= DateTime.DaysInMonth(Year, mo));
    }

    /// <summary>FHIR <c>date</c> at this value's precision, capped at day (time is dropped; caller decides whether that loses data).</summary>
    public string ToFhirDate() =>
        Month is null ? Year.ToString("D4", CultureInfo.InvariantCulture)
        : Day is null ? string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}")
        : string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}-{Day:D2}");

    /// <summary>Local wall-clock time (no offset), seconds zero-filled. Only valid when <see cref="HasTime"/>.</summary>
    public DateTime LocalDateTime => new(Year, Month!.Value, Day!.Value, Hour!.Value, Minute ?? 0, Second ?? 0, DateTimeKind.Unspecified);

    // Never print the value (it may be a birth date).
    public override string ToString() => $"V2DateTime({Precision})";
}

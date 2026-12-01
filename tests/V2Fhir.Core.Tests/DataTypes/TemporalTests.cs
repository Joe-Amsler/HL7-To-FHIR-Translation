using V2Fhir.Core.DataTypes;
using V2Fhir.Core.Diagnostics;
using V2Fhir.Core.Parsing;

namespace V2Fhir.Core.Tests.DataTypes;

public class TemporalTests
{
    private static readonly V2Position Pos = new("PV1", 1, 44, 1, 1, 1);
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    [Theory]
    [InlineData("2026", DateTimePrecision.Year, "2026")]
    [InlineData("202602", DateTimePrecision.Month, "2026-02")]
    [InlineData("20260228", DateTimePrecision.Day, "2026-02-28")]
    [InlineData("2026022813", DateTimePrecision.Hour, "2026-02-28")]
    [InlineData("202602281304", DateTimePrecision.Minute, "2026-02-28")]
    [InlineData("20260228130405", DateTimePrecision.Second, "2026-02-28")]
    [InlineData("20260228130405.1234", DateTimePrecision.FractionalSecond, "2026-02-28")]
    public void Parses_every_precision(string text, DateTimePrecision precision, string fhirDate)
    {
        var v = V2DateTime.TryParse(text)!;
        Assert.Equal(precision, v.Precision);
        Assert.Equal(fhirDate, v.ToFhirDate());
    }

    [Theory]
    [InlineData("")]
    [InlineData("26")]
    [InlineData("2026-02-28")]
    [InlineData("20260230")] // no Feb 30
    [InlineData("20261301")]
    [InlineData("2026022825")]
    [InlineData("20260228126")] // odd digit count
    [InlineData("20260228.5")] // fraction without seconds
    [InlineData("20260228120000+1500")]
    [InlineData("20260228120000+05")]
    [InlineData("abcd")]
    public void Rejects_invalid(string text) => Assert.Null(V2DateTime.TryParse(text));

    [Fact]
    public void Leap_day_is_valid() => Assert.NotNull(V2DateTime.TryParse("20280229"));

    [Theory]
    [InlineData("2026", "2026")]
    [InlineData("20260228", "2026-02-28")]
    [InlineData("20260228130405-0500", "2026-02-28T13:04:05-05:00")]
    [InlineData("20260228130405+0530", "2026-02-28T13:04:05+05:30")]
    [InlineData("20260228130405+0000", "2026-02-28T13:04:05+00:00")]
    [InlineData("20260228130405.12-0500", "2026-02-28T13:04:05.12-05:00")]
    [InlineData("20260228130405.123456-0500", "2026-02-28T13:04:05.123456-05:00")]
    public void DateTime_keeps_precision_and_offset(string text, string expected)
    {
        var issues = new List<Issue>();
        Assert.Equal(expected, new TemporalConverter(null).ToDateTime(V2DateTime.TryParse(text)!, Pos, issues));
        Assert.DoesNotContain(issues, i => i.Severity != IssueSeverity.Information);
    }

    [Fact]
    public void Minute_precision_zero_fills_seconds_and_says_so()
    {
        var issues = new List<Issue>();
        Assert.Equal("2026-02-28T13:04:00-05:00", new TemporalConverter(null).ToDateTime(V2DateTime.TryParse("202602281304-0500")!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.SecondsZeroFilled);
    }

    [Fact]
    public void No_offset_and_no_site_zone_keeps_only_the_date_with_warning()
    {
        var issues = new List<Issue>();
        Assert.Equal("2026-02-28", new TemporalConverter(null).ToDateTime(V2DateTime.TryParse("20260228130405")!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.MissingTimeZone && i.Severity == IssueSeverity.Warning);
    }

    [Theory]
    [InlineData("20260115083000", "2026-01-15T08:30:00-05:00")] // standard time
    [InlineData("20260715083000", "2026-07-15T08:30:00-04:00")] // daylight time
    public void Site_zone_is_dst_aware(string text, string expected)
    {
        var issues = new List<Issue>();
        Assert.Equal(expected, new TemporalConverter(NewYork).ToDateTime(V2DateTime.TryParse(text)!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.SiteTimeZoneApplied);
    }

    [Fact]
    public void Own_offset_wins_over_site_zone()
    {
        var issues = new List<Issue>();
        Assert.Equal("2026-07-15T08:30:00+01:00", new TemporalConverter(NewYork).ToDateTime(V2DateTime.TryParse("20260715083000+0100")!, Pos, issues));
        Assert.Empty(issues);
    }

    [Fact]
    public void Ambiguous_fall_back_time_uses_daylight_offset_with_warning()
    {
        var issues = new List<Issue>();
        // 2026-11-01 01:30 happens twice in New York.
        Assert.Equal("2026-11-01T01:30:00-04:00", new TemporalConverter(NewYork).ToDateTime(V2DateTime.TryParse("20261101013000")!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.AmbiguousLocalTime);
    }

    [Fact]
    public void Nonexistent_spring_forward_time_is_an_error_and_keeps_date()
    {
        var issues = new List<Issue>();
        // 2026-03-08 02:30 does not exist in New York.
        Assert.Equal("2026-03-08", new TemporalConverter(NewYork).ToDateTime(V2DateTime.TryParse("20260308023000")!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.InvalidLocalTime && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Instant_needs_time_and_offset()
    {
        var c = new TemporalConverter(null);
        var issues = new List<Issue>();
        Assert.Null(c.ToInstant(V2DateTime.TryParse("20260228")!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.PrecisionTooLow);
        issues.Clear();
        Assert.Null(c.ToInstant(V2DateTime.TryParse("20260228120000")!, Pos, issues));
        Assert.Contains(issues, i => i.Code == IssueCodes.MissingTimeZone && i.Severity == IssueSeverity.Error);
        issues.Clear();
        Assert.Equal("2026-02-28T12:00:00-05:00", c.ToInstant(V2DateTime.TryParse("20260228120000-0500")!, Pos, issues));
    }

    [Fact]
    public void Read_reports_bad_values_without_echoing_them()
    {
        var issues = new List<Issue>();
        Assert.Null(TemporalConverter.Read(V2Value.Of("19BADDATE"), Pos, issues));
        var issue = Assert.Single(issues);
        Assert.Equal(IssueCodes.BadDateTime, issue.Code);
        Assert.DoesNotContain("BADDATE", issue.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_does_not_leak() => Assert.DoesNotContain("1987", V2DateTime.TryParse("19870101")!.ToString(), StringComparison.Ordinal);
}

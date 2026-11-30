using GHOST.Application.Reports;

namespace GHOST.Tests.Reports;

/// <summary>D1: a sale lands on the shop's local calendar day, including across Egypt's summer time (UTC+3, last Friday of April to end of last Thursday of October).</summary>
public sealed class ReportDaysTests
{
    private static TimeZoneInfo Cairo() => TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    [Theory]
    [InlineData("2026-07-14T21:30:00Z", "2026-07-15")] // 00:30 summer time, already the next day
    [InlineData("2026-07-14T20:30:00Z", "2026-07-14")] // 23:30 summer time
    [InlineData("2026-01-14T21:30:00Z", "2026-01-14")] // 23:30 winter time, still the same day
    [InlineData("2026-01-14T22:30:00Z", "2026-01-15")] // 00:30 winter time
    [InlineData("2026-04-23T21:30:00Z", "2026-04-23")] // 23 Apr is the day before summer time starts, so UTC+2: 23:30 same day
    public void LocalDay_FollowsTheCairoClock(string utc, string expected)
    {
        var paidAt = DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture);

        // The 23 April row sits the day before summer time starts (24 April 2026), so Cairo is still UTC+2 there.
        var day = ReportDays.LocalDay(paidAt, Cairo());

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), day);
    }

    [Fact]
    public void LocalDay_SwitchDays_UseTheRuleOfThatMoment()
    {
        // Summer time ends at the end of Thursday 29 Oct 2026, so 22:30Z on 29 Oct is 00:30 UTC+2 on 30 Oct.
        Assert.Equal(new DateOnly(2026, 10, 30), ReportDays.LocalDay(DateTimeOffset.Parse("2026-10-29T22:30:00Z", System.Globalization.CultureInfo.InvariantCulture), Cairo()));
        // One day earlier it is still UTC+3: 22:30Z on 28 Oct is 01:30 on 29 Oct.
        Assert.Equal(new DateOnly(2026, 10, 29), ReportDays.LocalDay(DateTimeOffset.Parse("2026-10-28T22:30:00Z", System.Globalization.CultureInfo.InvariantCulture), Cairo()));
    }
}

using GHOST.Application.Common;

namespace GHOST.Tests;

/// <summary>
/// The venue's day rolls over at midnight in Cairo, not at midnight UTC and not at midnight on the machine
/// that happens to run the API. Egypt has summer time (UTC+3) again, so the UTC instant of the rollover
/// moves with the season: only the Africa/Cairo rules get both right.
/// </summary>
public sealed class VenueClockTests
{
    [Fact]
    public void Zone_is_Cairo()
        => Assert.Contains("Cairo", VenueClock.Zone.Id, StringComparison.OrdinalIgnoreCase);

    [Theory]
    // Winter (UTC+2): the venue's day flips at 22:00 UTC.
    [InlineData("2026-01-15T21:59:59+00:00", "2026-01-15")]
    [InlineData("2026-01-15T22:00:00+00:00", "2026-01-16")]
    [InlineData("2026-01-15T23:30:00+00:00", "2026-01-16")]
    // Summer (UTC+3, Egypt DST): the venue's day flips at 21:00 UTC.
    [InlineData("2026-07-15T20:59:59+00:00", "2026-07-15")]
    [InlineData("2026-07-15T21:00:00+00:00", "2026-07-16")]
    // A machine set to any other zone must not change the answer: the input is an absolute instant.
    [InlineData("2026-07-15T23:30:00+02:00", "2026-07-16")]
    public void Today_follows_the_Cairo_calendar(string instant, string expected)
        => Assert.Equal(DateOnly.Parse(expected), VenueClock.Today(DateTimeOffset.Parse(instant)));

    [Fact]
    public void LocalTime_reads_Cairo_wall_clock()
    {
        var winter = VenueClock.LocalTime(DateTimeOffset.Parse("2026-01-15T22:30:00+00:00"));
        Assert.Equal(new TimeSpan(2, 0, 0), winter.Offset);
        Assert.Equal(0, winter.TimeOfDay.Hours); // 00:30 in Cairo

        var summer = VenueClock.LocalTime(DateTimeOffset.Parse("2026-07-15T21:30:00+00:00"));
        Assert.Equal(new TimeSpan(3, 0, 0), summer.Offset);
        Assert.Equal(0, summer.TimeOfDay.Hours); // 00:30 in Cairo
    }

    [Theory]
    // Egypt changes the clock twice a year: forward at midnight on the last Friday of April, back at midnight at the end of
    // the last Thursday of October. In 2026 those are 24 April and 29 October. Both hours are read on the venue clock, so
    // an invoice printed either side of a change carries the wall clock the shop was actually living in.
    [InlineData("2026-04-23T21:59:59+00:00", "2026-04-23T23:59:59", 2, "2026-04-23")]
    [InlineData("2026-04-23T22:00:00+00:00", "2026-04-24T01:00:00", 3, "2026-04-24")] // 00:00 jumped to 01:00
    [InlineData("2026-04-24T20:00:00+00:00", "2026-04-24T23:00:00", 3, "2026-04-24")]
    [InlineData("2026-10-29T20:59:59+00:00", "2026-10-29T23:59:59", 3, "2026-10-29")]
    [InlineData("2026-10-29T21:00:00+00:00", "2026-10-29T23:00:00", 2, "2026-10-29")] // 24:00 went back to 23:00
    [InlineData("2026-10-30T20:00:00+00:00", "2026-10-30T22:00:00", 2, "2026-10-30")]
    public void Both_2026_clock_changes_are_read_on_the_venue_clock(string instant, string wallClock, int offsetHours, string day)
    {
        var local = VenueClock.LocalTime(DateTimeOffset.Parse(instant));
        Assert.Equal(DateTime.Parse(wallClock), local.DateTime);
        Assert.Equal(TimeSpan.FromHours(offsetHours), local.Offset);
        Assert.Equal(DateOnly.Parse(day), VenueClock.Today(DateTimeOffset.Parse(instant)));
    }

    [Theory]
    // DayStart is where a report or the dashboard decides "today" began. The offset must be the one in force at midnight,
    // not the one in force when the page was opened: on the two 2026 clock-change days those differ, and the old code used
    // the current one (owner's review, 4 Dec 2026). 24 April: 00:00 local does not exist, the day begins at 01:00 (+03:00).
    // 29 October: after the clocks went back, 00:00 local of that day was an hour earlier (+03:00).
    [InlineData("2026-01-15T10:00:00+00:00", "2026-01-14T22:00:00+00:00")] // winter day, +02:00
    [InlineData("2026-07-15T10:00:00+00:00", "2026-07-14T21:00:00+00:00")] // summer day, +03:00
    [InlineData("2026-04-24T10:00:00+00:00", "2026-04-23T22:00:00+00:00")] // the day the clocks jumped forward
    [InlineData("2026-10-29T21:30:00+00:00", "2026-10-28T21:00:00+00:00")] // after the clocks went back, 23:30 +02:00
    [InlineData("2026-10-29T22:30:00+00:00", "2026-10-29T22:00:00+00:00")] // 30 October 00:30 local
    public void DayStart_is_the_instant_the_venue_day_began(string instant, string expected)
        => Assert.Equal(DateTimeOffset.Parse(expected), VenueClock.DayStart(DateTimeOffset.Parse(instant)));

    [Fact]
    public void A_machine_with_time_zone_data_runs_on_the_real_cairo_rules()
    {
        Assert.Null(VenueClock.FallbackWarning);
        Assert.Equal(VenueClock.VenueTimeZoneId, VenueClock.Zone.Id);
    }

    [Fact]
    public void A_machine_without_time_zone_data_keeps_working_and_says_so()
    {
        var (zone, warning) = VenueClock.Resolve(_ => throw new TimeZoneNotFoundException());

        Assert.Equal("Cairo-fixed", zone.Id);
        Assert.Equal(TimeSpan.FromHours(2), zone.BaseUtcOffset);
        Assert.NotNull(warning);
        Assert.Contains("UTC+2", warning, StringComparison.Ordinal);
    }
}

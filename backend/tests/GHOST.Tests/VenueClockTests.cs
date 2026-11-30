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
}

using GHOST.Application.Common;

namespace GHOST.Tests.Reports;

/// <summary>
/// Audit finding A4: the dashboard's default range, when a caller omits dates, was a rolling 24 hours, so "today" could
/// include yesterday evening. The default is now the venue's own calendar day on the one Cairo clock.
/// </summary>
public sealed class VenueDayDefaultTests
{
    [Fact]
    public void The_venue_day_starts_at_cairo_midnight_not_twenty_four_hours_ago()
    {
        // 1 July 2026, 01:00 in Cairo (summer, UTC+3) is 30 June 22:00 UTC. The venue day began at Cairo midnight,
        // which is 30 June 21:00 UTC.
        var now = new DateTimeOffset(2026, 6, 30, 22, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 6, 30, 21, 0, 0, TimeSpan.Zero), VenueClock.DayStart(now));
        Assert.NotEqual(now.AddDays(-1), VenueClock.DayStart(now));
    }

    [Fact]
    public void A_moment_just_after_cairo_midnight_belongs_to_the_new_venue_day()
    {
        var justAfterMidnight = new DateTimeOffset(2026, 12, 3, 22, 5, 0, TimeSpan.Zero); // 00:05 on 4 Dec in Cairo (winter, UTC+2)
        Assert.Equal(new DateOnly(2026, 12, 4), VenueClock.Today(justAfterMidnight));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 22, 0, 0, TimeSpan.Zero), VenueClock.DayStart(justAfterMidnight));
    }
}

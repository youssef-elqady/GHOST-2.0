namespace GHOST.Application.Common;

/// <summary>
/// The one business clock of the venue: Africa/Cairo. Every place that decides "which day it is"
/// (business-day rollover, default dates, report days) uses this, so the shop's day never depends on the
/// machine's own time-zone setting or on a display preference in the browser. Egypt moves between UTC+2
/// and UTC+3, so a fixed offset is wrong in summer; if the machine has no time-zone data at all, fall
/// back to a fixed UTC+2 so the venue keeps working (the same fallback reports already used).
/// </summary>
public static class VenueClock
{
    public const string VenueTimeZoneId = "Africa/Cairo";

    private static readonly (TimeZoneInfo Zone, string? Warning) Loaded = Resolve(TimeZoneInfo.FindSystemTimeZoneById);

    public static TimeZoneInfo Zone => Loaded.Zone;

    /// <summary>
    /// Set when the machine had no time-zone data and the venue fell back to a fixed UTC+2. That fallback is right in
    /// winter and one hour wrong all summer, so the API reports it loudly at startup instead of printing invoices an hour
    /// off in silence. Null when the real Cairo rules are in force.
    /// </summary>
    public static string? FallbackWarning => Loaded.Warning;

    /// <summary>
    /// Resolves the venue zone, and says so when it had to fall back. Separated from the static field so the fallback can
    /// be exercised: a machine without time-zone data must keep working and must not do it quietly.
    /// </summary>
    public static (TimeZoneInfo Zone, string? Warning) Resolve(Func<string, TimeZoneInfo> find)
    {
        try
        {
            return (find(VenueTimeZoneId), null);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return (TimeZoneInfo.CreateCustomTimeZone("Cairo-fixed", TimeSpan.FromHours(2), "Cairo", "Cairo"),
                $"No time-zone data for {VenueTimeZoneId} on this machine: the venue clock fell back to a fixed UTC+2, " +
                "which is one hour behind Cairo all summer. Install time-zone data; until then every summer timestamp and " +
                "every day boundary is an hour off.");
        }
    }

    /// <summary>The venue's calendar day for a moment in time.</summary>
    public static DateOnly Today(DateTimeOffset utcNow)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, Zone).DateTime);

    /// <summary>
    /// The UTC instant at which the venue's calendar day began for a given moment. Used wherever a report or the
    /// dashboard defaults to "today", so the default is the shop's own day on the Cairo clock and never a rolling 24 hours.
    /// </summary>
    public static DateTimeOffset DayStart(DateTimeOffset utcNow) => DayStart(Today(utcNow));

    /// <summary>
    /// The UTC instant at which a given venue calendar day began. Any window that is a calendar month or a day on the
    /// shop's clock has to start here, not at a UTC midnight, or the first hours of the month land in the month before.
    /// </summary>
    public static DateTimeOffset DayStart(DateOnly day)
    {
        // The offset at midnight, not the offset at this moment (owner's review, 4 Dec 2026). On the two Cairo DST days
        // they differ by an hour, and using the current offset put the day's start an hour before the day really began.
        var midnight = new DateTime(day.Year, day.Month, day.Day, 0, 0, 0, DateTimeKind.Unspecified);
        if (Zone.IsInvalidTime(midnight))
        {
            // The clocks jumped forward at midnight, so the day begins where the jump lands (01:00 local on that day).
            var afterJump = midnight.AddHours(1);
            return new DateTimeOffset(afterJump, Zone.GetUtcOffset(afterJump)).ToUniversalTime();
        }
        // Midnight repeated (clocks went back over it): the day began at the earlier of the two, which is the larger offset.
        var offset = Zone.IsAmbiguousTime(midnight) ? Zone.GetAmbiguousTimeOffsets(midnight).Max() : Zone.GetUtcOffset(midnight);
        return new DateTimeOffset(midnight, offset).ToUniversalTime();
    }

    /// <summary>The venue's wall-clock reading for a moment in time.</summary>
    public static DateTimeOffset LocalTime(DateTimeOffset utcNow)
        => TimeZoneInfo.ConvertTime(utcNow, Zone);

    /// <summary>
    /// The venue's calendar month for a moment in time, as its first day (owner, 16 Dec 2026). A month read off the
    /// caller's own offset is the UTC month whenever the browser sends an ISO string, and 00:30 in Cairo on the 1st is
    /// 22:30Z on the last day of the month before it - so a salary paid in that first hour was settled against the wrong
    /// month. Anything that decides "which month is this" reads it here.
    /// </summary>
    public static DateOnly MonthOf(DateTimeOffset moment)
    {
        var day = Today(moment);
        return new DateOnly(day.Year, day.Month, 1);
    }
}

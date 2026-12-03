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
    public static TimeZoneInfo Zone { get; } = Load();

    private static TimeZoneInfo Load()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Cairo-fixed", TimeSpan.FromHours(2), "Cairo", "Cairo");
        }
    }

    /// <summary>The venue's calendar day for a moment in time.</summary>
    public static DateOnly Today(DateTimeOffset utcNow)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, Zone).DateTime);

    /// <summary>
    /// The UTC instant at which the venue's calendar day began for a given moment. Used wherever a report or the
    /// dashboard defaults to "today", so the default is the shop's own day on the Cairo clock and never a rolling 24 hours.
    /// </summary>
    public static DateTimeOffset DayStart(DateTimeOffset utcNow)
    {
        var local = LocalTime(utcNow);
        var midnight = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);
        return midnight.ToUniversalTime();
    }

    /// <summary>The venue's wall-clock reading for a moment in time.</summary>
    public static DateTimeOffset LocalTime(DateTimeOffset utcNow)
        => TimeZoneInfo.ConvertTime(utcNow, Zone);
}

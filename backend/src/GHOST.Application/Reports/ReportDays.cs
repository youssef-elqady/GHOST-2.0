namespace GHOST.Application.Reports;

/// <summary>The shop's calendar day for a moment in time. Egypt moves between UTC+2 and UTC+3, so a fixed offset is wrong in summer.</summary>
public static class ReportDays
{
    public static DateOnly LocalDay(DateTimeOffset paidAt, TimeZoneInfo zone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(paidAt, zone).DateTime);

    /// <summary>The Africa/Cairo zone. If the machine has no time zone data, falls back to a fixed UTC+2 so reports still run.</summary>
    public static TimeZoneInfo Cairo()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Cairo-fixed", TimeSpan.FromHours(2), "Cairo", "Cairo");
        }
    }
}

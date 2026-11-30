namespace GHOST.Application.Reports;

/// <summary>The shop's calendar day for a moment in time. Egypt moves between UTC+2 and UTC+3, so a fixed offset is wrong in summer.</summary>
public static class ReportDays
{
    public static DateOnly LocalDay(DateTimeOffset paidAt, TimeZoneInfo zone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(paidAt, zone).DateTime);

    /// <summary>The Africa/Cairo zone, from the one venue clock. Kept under its old name for existing callers.</summary>
    public static TimeZoneInfo Cairo() => Common.VenueClock.Zone;
}

namespace GHOST.Domain.Common;

/// <summary>
/// Monthly salary rule (user's decision, Dec 2): one shift is 12 hours of open cashier time; earned = monthly salary / 30 x shifts worked.
/// Rounding (assumption, not yet confirmed by the user): shifts = hours / 12 rounded to 2 decimals; earned rounded to 2 decimals, half away from zero.
/// </summary>
public static class WorkerPay
{
    public const decimal ShiftHours = 12m;
    public const decimal MonthDays = 30m;

    /// <summary>Open cashier hours, to 2 decimals.</summary>
    public static decimal Hours(decimal minutes) => decimal.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Approximate shifts from open minutes.</summary>
    public static decimal Shifts(decimal minutes) => decimal.Round(minutes / (ShiftHours * 60m), 2, MidpointRounding.AwayFromZero);

    public static decimal Earned(decimal monthlySalary, decimal shifts) => decimal.Round(monthlySalary * shifts / MonthDays, 2, MidpointRounding.AwayFromZero);
}

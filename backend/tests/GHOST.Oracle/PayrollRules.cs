namespace GHOST.Oracle;

/// <summary>
/// Payroll rules (owner, 2 Dec 2026 13:57, confirmed 14:01; 4-5 Dec 2026): a monthly worker earns
/// monthly salary / 30 x shifts worked, where one shift is 12 hours of open cashier time; a day-rate worker earns the
/// rate in force on each attended day. Both to two decimals, half away from zero.
/// </summary>
public static class PayrollRules
{
    public const decimal ShiftHours = 12m;
    public const decimal MonthDays = 30m;

    public static decimal Shifts(decimal openMinutes) => Money.RoundMoney(openMinutes / (ShiftHours * 60m));

    public static decimal Hours(decimal openMinutes) => Money.RoundMoney(openMinutes / 60m);

    public static decimal MonthlyEarned(decimal monthlySalary, decimal openMinutes)
        => Money.RoundMoney(monthlySalary * Shifts(openMinutes) / MonthDays);

    public static decimal DayRateEarned(decimal dailyRate, int presentDays)
        => Money.RoundMoney(dailyRate * presentDays);

    /// <summary>The rate in force on a day: the newest rate that starts on or before it, or null when there is none.</summary>
    public static decimal? RateOn(IEnumerable<(DateOnly EffectiveFrom, decimal Rate)> rates, DateOnly day)
    {
        decimal? found = null;
        var from = DateOnly.MinValue;
        foreach (var rate in rates.Where(r => r.EffectiveFrom <= day))
        {
            if (found is null || rate.EffectiveFrom >= from)
            {
                found = rate.Rate;
                from = rate.EffectiveFrom;
            }
        }
        return found;
    }
}

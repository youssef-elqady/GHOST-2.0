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

    /// <summary>
    /// The day rate in force on a day: the newest row that starts on or before it and has not ended before it. Null when
    /// the person has none in force that day, which is what lets a monthly salary take over after a rate ends.
    /// </summary>
    public static decimal? RateOn(IReadOnlyList<Entities.WorkerDayRate> rates, Guid workerId, DateOnly day)
    {
        decimal? found = null;
        var from = DateOnly.MinValue;
        foreach (var rate in rates.Where(r => r.WorkerId == workerId && r.PaysFor(day)))
        {
            if (found is null || rate.EffectiveFrom >= from) { found = rate.DailyRate; from = rate.EffectiveFrom; }
        }
        return found;
    }

    /// <summary>
    /// What the attended days of one worker earned: each present day at the rate in force on that day. This is the only
    /// copy of the rule - the month balance and the single-month helper both come through here.
    /// </summary>
    public static decimal EarnedByAttendance(IReadOnlyList<Entities.WorkerDayRate> rates, IEnumerable<Entities.WorkerAttendance> present, Guid workerId)
        => decimal.Round(present.Where(a => a.WorkerId == workerId && a.IsPresent).Sum(a => RateOn(rates, workerId, a.Day) ?? 0m), 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Whether any day rate covers a day of that range. A rate that ends in the middle of a month still pays the days it
    /// covered, so the month is a day-rate month even though the last day of it is not.
    /// </summary>
    public static bool HasRateInRange(IReadOnlyList<Entities.WorkerDayRate> rates, Guid workerId, DateOnly firstDay, DateOnly lastDay)
        => rates.Any(r => r.WorkerId == workerId && r.EffectiveFrom <= lastDay && (r.EndsOn is null || r.EndsOn >= firstDay));

    /// <summary>The first day a day rate applies from, or null when the person has never had one.</summary>
    public static DateOnly? FirstDayRateFrom(IReadOnlyList<Entities.WorkerDayRate> rates, Guid workerId)
    {
        DateOnly? first = null;
        foreach (var rate in rates.Where(r => r.WorkerId == workerId))
            if (first is null || rate.EffectiveFrom < first) first = rate.EffectiveFrom;
        return first;
    }
}

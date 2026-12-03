namespace GHOST.Domain.Services;

public static class SessionBillingCalculator
{
    /// <summary>
    /// Calculates the total session charge from each segment's billable duration
    /// and the hourly rate captured when that segment began.
    /// The unrounded segment amounts are summed first, then the session total is rounded once to the nearest whole
    /// EGP: .50 to .99 goes up, .01 to .49 goes down (his rule, 3 Dec 2026, 22:30).
    /// </summary>
    public static decimal CalculateTotalAmount(
        IEnumerable<(TimeSpan BillableDuration, decimal AppliedHourlyRate)> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        decimal rawTotal = 0m;

        foreach (var (billableDuration, appliedHourlyRate) in segments)
        {
            if (billableDuration < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(
                    nameof(segments),
                    "Billable duration cannot be negative.");

            if (appliedHourlyRate <= 0m)
                throw new ArgumentOutOfRangeException(
                    nameof(segments),
                    "Applied hourly rate must be greater than zero.");

            var segmentRawCost =
                billableDuration.Ticks
                * appliedHourlyRate
                / TimeSpan.TicksPerHour;

            rawTotal += segmentRawCost;
        }

        // Nearest whole pound, half away from zero: 1.44 -> 1, 1.50 -> 2, 1.49 -> 1. His rule (22:30), replacing
        // the earlier round-up-once rule. A total under half a pound rounds to zero.
        return decimal.Round(rawTotal, 0, MidpointRounding.AwayFromZero);
    }
}

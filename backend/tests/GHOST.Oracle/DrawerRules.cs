namespace GHOST.Oracle;

public enum CloseOutcome
{
    Matched = 0,
    Surplus = 1,
    Shortfall = 2
}

/// <summary>
/// The drawer (owner, 29 Nov 2026 21:00-23:39): expected cash is the opening amount plus every cash-in minus every
/// cash-out, never set directly. A count at or above the expected amount is a match or a surplus; a count below it is
/// a shortfall and needs a written reason before the shift closes.
/// </summary>
public static class DrawerRules
{
    public static decimal ExpectedCash(decimal openingCash, IEnumerable<decimal> signedAmounts)
    {
        var total = openingCash;
        foreach (var amount in signedAmounts)
            total += amount;
        return total;
    }

    public static CloseOutcome Classify(decimal counted, decimal expected)
        => counted == expected ? CloseOutcome.Matched
            : counted > expected ? CloseOutcome.Surplus
            : CloseOutcome.Shortfall;

    public static bool ReasonRequired(decimal counted, decimal expected)
        => Classify(counted, expected) == CloseOutcome.Shortfall;

    /// <summary>A cash movement is worth at most two decimals and must be above zero.</summary>
    public static bool IsValidMovementAmount(decimal amount)
        => amount > 0m && Money.HasAtMost(amount, Money.MoneyDecimals);
}

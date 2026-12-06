namespace GHOST.Oracle;

public enum DiscountKind
{
    None = 0,
    Fixed = 1,
    Percent = 2
}

/// <summary>
/// Discount rules (owner, 25 Nov 2026 14:29 and 3 Dec 2026 07:53): an Admin approves every discount and gives a
/// reason; products and play time each have their own maximum percent; a percent discount rounds DOWN so the invoice
/// total stays whole; a discount that makes the invoice zero is refused unless the Admin allowed zero-total invoices.
/// </summary>
public static class DiscountRules
{
    /// <summary>Defaults from the owner's rule: 10% on products, 50% on play time, 100% only by explicit setting.</summary>
    public const decimal DefaultMaxProductPercent = 10m;
    public const decimal DefaultMaxGamingPercent = 50m;

    public static decimal PercentAmount(decimal subtotal, decimal percent) => decimal.Floor(subtotal * percent / 100m);

    public static decimal FixedAmount(decimal value) => value;

    /// <summary>The most an invoice may carry: each kind of line at its own maximum percent.</summary>
    public static decimal MaxAllowed(decimal productSubtotal, decimal gamingSubtotal, decimal maxProductPercent, decimal maxGamingPercent)
        => productSubtotal * maxProductPercent / 100m + gamingSubtotal * maxGamingPercent / 100m;

    /// <summary>The discount amount a valid request produces, or null when the request must be refused.</summary>
    public static decimal? Amount(DiscountKind kind, decimal value, decimal subtotal, decimal productSubtotal, decimal gamingSubtotal,
        decimal maxProductPercent, decimal maxGamingPercent, bool allowZeroTotal, bool hasApprover, bool hasReason)
    {
        if (!hasApprover || !hasReason || value <= 0m)
            return null;

        decimal amount;
        switch (kind)
        {
            case DiscountKind.Fixed:
                amount = FixedAmount(value);
                break;
            case DiscountKind.Percent:
                if (value > 100m) return null;
                amount = PercentAmount(subtotal, value);
                break;
            default:
                return null;
        }

        if (amount > subtotal)
            return null;
        if (maxProductPercent is < 0m or > 100m || maxGamingPercent is < 0m or > 100m)
            return null;
        if (amount > MaxAllowed(productSubtotal, gamingSubtotal, maxProductPercent, maxGamingPercent))
            return null;
        if (amount == subtotal && !allowZeroTotal)
            return null;
        return amount;
    }
}

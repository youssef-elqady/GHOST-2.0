namespace GHOST.Oracle;

/// <summary>
/// Customer debt rules (owner, 30 Nov - 4 Dec 2026): an invoice is only partly paid when the cashier explicitly chose
/// the debt option and named the customer; the debt is the invoice total minus the cash actually received; a later
/// payment is cash into the open drawer, never above what is left, and settles the oldest debt first.
/// </summary>
public static class DebtRules
{
    public static decimal Remaining(decimal amount, decimal paid) => amount - paid;

    public static bool CanPay(decimal amount, decimal paid, decimal payment)
        => payment > 0m && Money.HasAtMost(payment, Money.MoneyDecimals) && payment <= Remaining(amount, paid);

    /// <summary>Splits one payment across debts, oldest first, never overpaying any of them.</summary>
    public static IReadOnlyList<decimal> SettleOldestFirst(IReadOnlyList<decimal> openBalances, decimal payment)
    {
        var applied = new decimal[openBalances.Count];
        var left = payment;
        for (var i = 0; i < openBalances.Count && left > 0m; i++)
        {
            var take = Math.Min(left, openBalances[i]);
            applied[i] = take;
            left -= take;
        }
        return applied;
    }

    public static decimal TotalOutstanding(IEnumerable<decimal> openBalances) => openBalances.Sum();
}

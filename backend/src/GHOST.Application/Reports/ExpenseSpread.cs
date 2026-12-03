namespace GHOST.Application.Reports;

/// <summary>One expense that spans months: its category, amount, first covered month and month count.</summary>
public sealed record SpreadExpenseInput(string Category, decimal Amount, DateOnly FirstMonth, int CoveredMonths);

public sealed record SpreadCategoryRow(string Category, decimal TotalAmount, int Months, decimal PerMonth);

/// <summary>
/// Spreads multi-month bills (electricity, internet) over their months. Approximate, read-only math for
/// the profit view; it never changes an invoice, a price or a cash figure.
/// </summary>
public static class ExpenseSpread
{
    /// <summary>Per-category monthly rate across the spread bills: sum of each bill's amount / its months.</summary>
    public static IReadOnlyList<SpreadCategoryRow> PerCategory(IEnumerable<SpreadExpenseInput> expenses)
        => expenses
            .Where(e => e.CoveredMonths > 1)
            .GroupBy(e => e.Category)
            .Select(g => new SpreadCategoryRow(
                g.Key,
                g.Sum(e => e.Amount),
                g.Sum(e => e.CoveredMonths),
                decimal.Round(g.Sum(e => e.Amount / e.CoveredMonths), 2)))
            .OrderByDescending(r => r.PerMonth)
            .ToArray();

    /// <summary>The share of spread bills that falls inside [from, to], counted in whole months.</summary>
    public static decimal AllocatedForPeriod(IEnumerable<SpreadExpenseInput> expenses, DateOnly from, DateOnly to)
    {
        var first = new DateOnly(from.Year, from.Month, 1);
        var last = new DateOnly(to.Year, to.Month, 1);
        var total = 0m;
        foreach (var e in expenses.Where(e => e.CoveredMonths > 1))
        {
            var start = new DateOnly(e.FirstMonth.Year, e.FirstMonth.Month, 1);
            var end = start.AddMonths(e.CoveredMonths - 1);
            var overlapFrom = start > first ? start : first;
            var overlapTo = end < last ? end : last;
            var months = ((overlapTo.Year - overlapFrom.Year) * 12 + overlapTo.Month - overlapFrom.Month) + 1;
            if (months > 0)
                total += (e.Amount / e.CoveredMonths) * months;
        }
        return decimal.Round(total, 2);
    }
}

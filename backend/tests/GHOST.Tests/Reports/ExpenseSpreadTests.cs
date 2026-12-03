using GHOST.Application.Reports;

namespace GHOST.Tests.Reports;

/// <summary>
/// Bills that cover several months (electricity, internet) are spread over their months so the owner
/// sees an APPROXIMATE monthly cost and a net figure after the spread. Approximate only: it never
/// touches prices, invoices, or the cash ledger.
/// </summary>
public sealed class ExpenseSpreadTests
{
    private static SpreadExpenseInput Bill(string category, decimal amount, int year, int month, int months)
        => new(category, amount, new DateOnly(year, month, 1), months);

    [Fact]
    public void PerMonth_DividesTheBillOverItsMonths()
    {
        var rows = ExpenseSpread.PerCategory(new[] { Bill("كهرباء", 600m, 2026, 1, 3) });
        var row = Assert.Single(rows);
        Assert.Equal("كهرباء", row.Category);
        Assert.Equal(600m, row.TotalAmount);
        Assert.Equal(3, row.Months);
        Assert.Equal(200m, row.PerMonth);
    }

    [Fact]
    public void PerCategory_SumsBillsOfTheSameCategory()
    {
        var rows = ExpenseSpread.PerCategory(new[]
        {
            Bill("كهرباء", 600m, 2026, 1, 3),
            Bill("كهرباء", 300m, 2026, 4, 3),
            Bill("نت", 1200m, 2026, 1, 12),
        });
        Assert.Equal(2, rows.Count);
        var electric = Assert.Single(rows, r => r.Category == "كهرباء");
        Assert.Equal(900m, electric.TotalAmount);
        Assert.Equal(300m, electric.PerMonth); // 600/3 + 300/3 run at different times but the monthly rate is the sum of active rates
    }

    [Fact]
    public void AllocatedForPeriod_CountsOnlyTheOverlappingMonths()
    {
        // Bill paid Jan covering Jan..Mar; the Feb..Feb period gets exactly one third.
        var allocated = ExpenseSpread.AllocatedForPeriod(
            new[] { Bill("كهرباء", 600m, 2026, 1, 3) },
            new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));
        Assert.Equal(200m, allocated);
    }

    [Fact]
    public void AllocatedForPeriod_IgnoresMonthsOutsideThePeriod()
    {
        var allocated = ExpenseSpread.AllocatedForPeriod(
            new[] { Bill("كهرباء", 600m, 2026, 1, 3) },
            new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30));
        Assert.Equal(0m, allocated);
    }

    [Fact]
    public void SingleMonthExpenses_AreNotSpread()
    {
        var rows = ExpenseSpread.PerCategory(new[] { Bill("كهرباء", 600m, 2026, 1, 1) });
        Assert.Empty(rows);
    }
}

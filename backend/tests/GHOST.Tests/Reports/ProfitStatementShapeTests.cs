using System.Text.Json;
using GHOST.Application.Reports;

namespace GHOST.Tests.Reports;

/// <summary>
/// The statement's product cost already contains the cost of what staff took, and a field called plain "staffCost" sat
/// next to it inviting any screen to add the two. The run that found it had productCost 229.24 (219.24 of goods plus
/// 10 of staff cost) and gross profit 510 - 229.24 = 280.76, which is the proof that the 10 is inside.
///
/// The field now says it is inside, so nothing can add it twice by accident.
/// </summary>
public sealed class ProfitStatementShapeTests
{
    private static ProfitStatement Statement()
        => ProfitMath.Compute(new ProfitInputs(
            GrossRevenue: 510m,
            Refunds: 0m,
            GamingRevenue: 0m,
            ProductRevenue: 300m,
            Discounts: 0m,
            ProductCost: 219.24m,
            Expenses: 0m,
            Withdrawals: 0m,
            StockPurchases: 0m,
            StaffRevenue: 0m,
            StaffCost: 10m));

    [Fact]
    public void The_staff_cost_is_published_as_inside_the_product_cost_never_beside_it()
    {
        var json = JsonSerializer.Serialize(Statement()).ToLowerInvariant();

        Assert.DoesNotContain("\"staffcost\"", json);
        Assert.Contains("staffcostincludedinproductcost", json);
    }

    [Fact]
    public void The_product_cost_carries_the_staff_cost_and_gross_profit_is_net_revenue_minus_that_one_figure()
    {
        var statement = Statement();

        Assert.Equal(229.24m, statement.ProductCost);
        Assert.Equal(280.76m, statement.GrossProfit);
        Assert.Equal(statement.NetRevenue - statement.ProductCost, statement.GrossProfit);
    }
}

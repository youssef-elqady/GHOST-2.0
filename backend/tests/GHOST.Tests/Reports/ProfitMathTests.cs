using GHOST.Application.Reports;

namespace GHOST.Tests.Reports;

/// <summary>
/// The profit statement is plain arithmetic over server figures, and it is the number the owner will trust, so the
/// rules are pinned: refunds reduce revenue, the cost of products sold is a cost, expenses come off the gross profit,
/// and owner withdrawals and stock purchases are never treated as expenses.
/// </summary>
public sealed class ProfitMathTests
{
    private static ProfitStatement Compute(decimal gross = 1000m, decimal refunds = 0m, decimal productCost = 300m, decimal expenses = 200m, decimal withdrawals = 50m, decimal stockPurchases = 400m)
        => ProfitMath.Compute(new ProfitInputs(gross, refunds, 600m, 400m, 0m, productCost, expenses, withdrawals, stockPurchases));

    [Fact]
    public void NetRevenue_IsGrossMinusRefunds()
        => Assert.Equal(950m, Compute(refunds: 50m).NetRevenue);

    [Fact]
    public void GrossProfit_IsNetRevenueMinusCostOfProductsSold()
        => Assert.Equal(700m, Compute().GrossProfit);

    [Fact]
    public void NetProfit_IsGrossProfitMinusExpenses()
        => Assert.Equal(500m, Compute().NetProfit);

    [Fact]
    public void WithdrawalsAndStockPurchases_DoNotChangeNetProfit()
    {
        var withDrawings = Compute(withdrawals: 5000m, stockPurchases: 9000m);
        Assert.Equal(500m, withDrawings.NetProfit);
        Assert.Equal(5000m, withDrawings.Withdrawals);
        Assert.Equal(9000m, withDrawings.StockPurchases);
    }

    [Fact]
    public void NetMargin_IsProfitOverNetRevenue()
        => Assert.Equal(50m, Compute().NetMarginPercent);

    [Fact]
    public void A_Loss_IsReportedAsNegative()
    {
        var loss = Compute(gross: 100m, productCost: 80m, expenses: 50m);
        Assert.Equal(-30m, loss.NetProfit);
        Assert.Equal(-30m, loss.NetMarginPercent);
    }

    [Fact]
    public void NoRevenue_GivesZeroMarginInsteadOfDividingByZero()
        => Assert.Equal(0m, Compute(gross: 0m, refunds: 0m, productCost: 0m, expenses: 0m).NetMarginPercent);

    [Fact]
    public void ItemMargin_IsProfitOverRevenue()
    {
        Assert.Equal(40m, ProfitMath.MarginPercent(100m, 40m));
        Assert.Equal(0m, ProfitMath.MarginPercent(0m, 0m));
    }
}

public sealed class ProfitMathStaffTests
{
    [Fact]
    public void StaffConsumption_AddsRevenueAndCost_SoTheGoodsAreNeverFree()
    {
        // Sold 100 of goods, cost 40; staff took goods charged at 30 that cost the shop 20.
        var statement = ProfitMath.Compute(new ProfitInputs(
            100m, 0m, 0m, 100m, 0m, 40m, 0m, 0m, 0m, StaffRevenue: 30m, StaffCost: 20m));

        Assert.Equal(130m, statement.NetRevenue);
        Assert.Equal(60m, statement.ProductCost);
        Assert.Equal(70m, statement.GrossProfit);
        Assert.Equal(30m, statement.StaffRevenue);
    }

    [Fact]
    public void His_shift_lines_add_up_and_a_missing_cost_is_reported_as_unknown()
    {
        // His real numbers: one invoice of 49 play time + 60 products = 109, plus a 40 staff cup, no refunds.
        // The statement must show the three revenue lines that add up to the net, and must say the cost is unknown
        // when nothing was ever priced in (so a 100% margin is never presented as a real one).
        var statement = ProfitMath.Compute(new ProfitInputs(
            GrossRevenue: 109m, Refunds: 0m, GamingRevenue: 49m, ProductRevenue: 60m, Discounts: 0m,
            ProductCost: 0m, Expenses: 0m, Withdrawals: 0m, StockPurchases: 0m,
            StaffRevenue: 40m, StaffCost: 0m));

        Assert.Equal(109m, statement.GamingRevenue + statement.ProductRevenue);
        Assert.Equal(109m, statement.InvoicesRevenue);
        Assert.Equal(149m, statement.NetRevenue);
        // The item lines are before the discount, the invoice total is after it, so the discount belongs in this
        // identity. This fixture has no discount, which is why it used to pass without it - see
        // ProfitStatementDiscountTests for the same identity on a period that did carry one.
        Assert.Equal(statement.NetRevenue,
            statement.GamingRevenue + statement.ProductRevenue + statement.StaffRevenue - statement.Refunds - statement.Discounts);
        Assert.False(statement.ProductCostKnown, "a zero cost with sold products means the cost was never recorded");
    }

    [Fact]
    public void A_recorded_cost_is_reported_as_known()
    {
        var statement = ProfitMath.Compute(new ProfitInputs(
            109m, 0m, 49m, 60m, 0m, ProductCost: 18m, 0m, 0m, 0m, StaffRevenue: 0m, StaffCost: 0m));

        Assert.True(statement.ProductCostKnown);
    }
}

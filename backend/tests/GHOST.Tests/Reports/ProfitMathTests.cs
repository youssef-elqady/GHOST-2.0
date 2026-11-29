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
}

namespace GHOST.Application.Reports;

/// <summary>The figures a profit statement is built from. Every one comes from an existing server query.</summary>
public sealed record ProfitInputs(
    decimal GrossRevenue,
    decimal Refunds,
    decimal GamingRevenue,
    decimal ProductRevenue,
    decimal Discounts,
    decimal ProductCost,
    decimal Expenses,
    decimal Withdrawals,
    decimal StockPurchases);

public sealed record ProfitStatement(
    decimal GrossRevenue,
    decimal Refunds,
    decimal NetRevenue,
    decimal GamingRevenue,
    decimal ProductRevenue,
    decimal Discounts,
    decimal ProductCost,
    decimal GrossProfit,
    decimal OperatingExpenses,
    decimal NetProfit,
    decimal NetMarginPercent,
    decimal Withdrawals,
    decimal StockPurchases);

/// <summary>
/// The profit statement as plain arithmetic, so the rule is testable without a database:
/// net revenue = sales − refunds; gross profit = net revenue − cost of the products sold;
/// net profit = gross profit − operating expenses. Owner withdrawals and stock purchases are shown but are not
/// expenses of the period (a withdrawal is not a cost, a purchase is stock, not a consumed cost).
/// </summary>
public static class ProfitMath
{
    public static ProfitStatement Compute(ProfitInputs inputs)
    {
        var netRevenue = inputs.GrossRevenue - inputs.Refunds;
        var grossProfit = netRevenue - inputs.ProductCost;
        var netProfit = grossProfit - inputs.Expenses;
        var margin = netRevenue == 0 ? 0m : decimal.Round(netProfit / netRevenue * 100m, 2, MidpointRounding.AwayFromZero);

        return new ProfitStatement(
            inputs.GrossRevenue,
            inputs.Refunds,
            netRevenue,
            inputs.GamingRevenue,
            inputs.ProductRevenue,
            inputs.Discounts,
            inputs.ProductCost,
            grossProfit,
            inputs.Expenses,
            netProfit,
            margin,
            inputs.Withdrawals,
            inputs.StockPurchases);
    }

    /// <summary>Profit per sold unit and its margin, for one product. Zero revenue means no margin to report.</summary>
    public static decimal MarginPercent(decimal revenue, decimal profit)
        => revenue == 0 ? 0m : decimal.Round(profit / revenue * 100m, 2, MidpointRounding.AwayFromZero);
}

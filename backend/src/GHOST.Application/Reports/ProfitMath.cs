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
    decimal StockPurchases,
    decimal StaffRevenue = 0m,
    decimal StaffCost = 0m,
    /// <summary>Cost of goods that came back on the shelf with a refund in the period: it leaves the cost of goods.</summary>
    decimal ReturnedToStockCost = 0m,
    /// <summary>What customers still owe on unpaid invoices: shown beside the statement, never inside revenue or profit.</summary>
    decimal OutstandingDebt = 0m);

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
    decimal StockPurchases,
    decimal StaffRevenue,
    decimal StaffCost,
    /// <summary>Revenue from invoices alone (play time + products). Staff consumption is its own line, never folded in here.</summary>
    decimal InvoicesRevenue = 0m,
    /// <summary>False when products were sold but no cost was ever recorded for them: a margin is then unknown, not 100%.</summary>
    bool ProductCostKnown = true,
    /// <summary>
    /// Cost of the goods a refund put back on the shelf in the period. It is already taken out of the profit below, so a
    /// reader must not subtract it twice; the goods that never came back (a made drink) keep their cost in ProductCost.
    /// </summary>
    decimal ReturnedToStockCost = 0m,
    /// <summary>
    /// What customers still owe the venue on invoices they did not pay in full. It is a balance, not a figure of the
    /// period, and it is deliberately outside the statement's arithmetic: revenue was recognised at the sale (owner,
    /// 6 Dec 2026), so this money is not counted in profit until it is actually collected.
    /// </summary>
    decimal OutstandingDebt = 0m);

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
        // What staff take is a real sale at their price: it adds revenue and costs the shop what the goods cost.
        var netRevenue = inputs.GrossRevenue + inputs.StaffRevenue - inputs.Refunds;
        // Goods a refund put back on the shelf are not a cost any more (owner, 6 Dec 2026: "تكلفتها ترجع طبعا"): the sale
        // gave its money back and the goods returned, so an undone sale costs the shop nothing. A drink already made and
        // consumed never comes back to stock, so its cost stays here.
        var grossProfit = netRevenue - (inputs.ProductCost + inputs.StaffCost - inputs.ReturnedToStockCost);
        var netProfit = grossProfit - inputs.Expenses;
        var margin = netRevenue == 0 ? 0m : decimal.Round(netProfit / netRevenue * 100m, 2, MidpointRounding.AwayFromZero);

        return new ProfitStatement(
            inputs.GrossRevenue,
            inputs.Refunds,
            netRevenue,
            inputs.GamingRevenue,
            inputs.ProductRevenue,
            inputs.Discounts,
            inputs.ProductCost + inputs.StaffCost,
            grossProfit,
            inputs.Expenses,
            netProfit,
            margin,
            inputs.Withdrawals,
            inputs.StockPurchases,
            inputs.StaffRevenue,
            inputs.StaffCost,
            inputs.GrossRevenue,
            inputs.ProductCost + inputs.StaffCost > 0 || inputs.ProductRevenue + inputs.StaffRevenue == 0,
            inputs.ReturnedToStockCost,
            inputs.OutstandingDebt);
    }

    /// <summary>Profit per sold unit and its margin, for one product. Zero revenue means no margin to report.</summary>
    public static decimal MarginPercent(decimal revenue, decimal profit)
        => revenue == 0 ? 0m : decimal.Round(profit / revenue * 100m, 2, MidpointRounding.AwayFromZero);
}

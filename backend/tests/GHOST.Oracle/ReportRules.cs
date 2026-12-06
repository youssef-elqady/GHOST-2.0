namespace GHOST.Oracle;

public sealed record ProfitRuleResult(
    decimal NetRevenue,
    decimal ProductCost,
    decimal GrossProfit,
    decimal NetProfit,
    decimal MarginPercent,
    bool ProductCostKnown);

/// <summary>
/// Reporting rules (owner, 25 Nov 2026 15:04-15:09; 6 Dec 2026): every report shows gross sales, refunds dated on
/// the refund date, and net sales; refunded invoices are not net sales; profit subtracts the cost of the goods that
/// stayed sold; owner withdrawals and stock purchases are shown but are not period costs; money customers still owe
/// is a balance outside the statement.
/// </summary>
public static class ReportRules
{
    public static ProfitRuleResult Profit(
        decimal grossRevenue,
        decimal staffRevenue,
        decimal refunds,
        decimal productCost,
        decimal staffCost,
        decimal returnedToStockCost,
        decimal expenses,
        decimal productRevenue)
    {
        var netRevenue = grossRevenue + staffRevenue - refunds;
        var totalCost = productCost + staffCost - returnedToStockCost;
        var grossProfit = netRevenue - totalCost;
        var netProfit = grossProfit - expenses;
        var margin = netRevenue == 0m ? 0m : Money.RoundMoney(netProfit / netRevenue * 100m);
        var costKnown = productCost + staffCost > 0m || productRevenue + staffRevenue == 0m;
        return new ProfitRuleResult(netRevenue, productCost + staffCost, grossProfit, netProfit, margin, costKnown);
    }

    public static decimal MarginPercent(decimal revenue, decimal profit)
        => revenue == 0m ? 0m : Money.RoundMoney(profit / revenue * 100m);

    /// <summary>
    /// Splits a billed gaming line across play types in proportion to each slice's raw amount, in whole piasters,
    /// with the leftover piasters going to the largest remainders, so the parts always add back to the line exactly.
    /// </summary>
    public static IReadOnlyList<(string PlayType, decimal Amount)> AllocateGamingLine(
        decimal lineTotal,
        IReadOnlyList<(string PlayType, long BillableTicks, decimal HourlyRate)> slices)
    {
        if (slices.Count == 0)
            return lineTotal == 0m ? Array.Empty<(string, decimal)>() : new[] { ("Single", lineTotal) };

        var raw = slices.Select(s => s.BillableTicks * s.HourlyRate / TimeSpan.TicksPerHour).ToArray();
        var rawTotal = raw.Sum();
        if (rawTotal <= 0m)
            return new[] { (slices[0].PlayType, lineTotal) };

        var cents = lineTotal * 100m;
        var exact = raw.Select(r => cents * r / rawTotal).ToArray();
        var parts = exact.Select(e => decimal.Floor(e)).ToArray();
        var leftover = (int)(cents - parts.Sum());
        var order = exact.Select((e, i) => (Remainder: e - parts[i], Index: i))
            .OrderByDescending(x => x.Remainder)
            .ThenBy(x => x.Index)
            .ToArray();
        for (var i = 0; i < leftover; i++)
            parts[order[i % order.Length].Index] += 1m;

        var byType = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var sequence = new List<string>();
        for (var i = 0; i < slices.Count; i++)
        {
            var type = slices[i].PlayType;
            if (!byType.ContainsKey(type)) sequence.Add(type);
            byType[type] = byType.TryGetValue(type, out var already) ? already + parts[i] / 100m : parts[i] / 100m;
        }
        return sequence.Select(type => (type, byType[type])).ToArray();
    }
}

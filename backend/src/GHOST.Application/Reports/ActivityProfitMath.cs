namespace GHOST.Application.Reports;

/// <summary>One row of the profit-by-activity statement: a month and an activity (Single, Multi, Movie or Products).</summary>
public sealed record ActivityProfitRow(
    string Month,
    string Activity,
    decimal Revenue,
    decimal DirectCost,
    decimal GrossProfit,
    decimal MarginPercent);

/// <summary>
/// Splitting a billed gaming line across play types. The invoice bills ceiling(raw total), so a naive per-segment
/// rounding would drift from the cash the drawer actually saw; the split here uses largest remainder on whole
/// piasters, and the parts always sum to the invoice line exactly.
/// </summary>
public static class ActivityProfitMath
{
    public sealed record GamingSlice(string PlayType, long BillableTicks, decimal HourlyRate);

    public static IReadOnlyList<(string PlayType, decimal Amount)> AllocateGamingLine(
        decimal lineTotal, IReadOnlyList<GamingSlice> segments)
    {
        if (segments.Count == 0)
            return lineTotal == 0m
                ? Array.Empty<(string, decimal)>()
                : new[] { ("Single", lineTotal) };

        var raws = segments
            .Select(s => s.BillableTicks * s.HourlyRate / TimeSpan.TicksPerHour)
            .ToArray();
        var rawTotal = raws.Sum();
        if (rawTotal <= 0m)
            return new[] { (segments[0].PlayType, lineTotal) };

        var cents = lineTotal * 100m;
        var exact = raws.Select(r => cents * r / rawTotal).ToArray();
        var floors = exact.Select(Math.Floor).ToArray();
        var remaining = (int)(cents - floors.Sum());
        var byFraction = exact
            .Select((e, i) => (Fraction: e - floors[i], Index: i))
            .OrderByDescending(x => x.Fraction)
            .ToArray();
        for (var k = 0; k < remaining; k++)
            floors[byFraction[k % byFraction.Length].Index] += 1m;

        return segments
            .Select((s, i) => (s.PlayType, Amount: floors[i] / 100m))
            .GroupBy(x => x.PlayType)
            .Select(g => (g.Key, g.Sum(x => x.Amount)))
            .ToList();
    }

    public static decimal MarginPercent(decimal revenue, decimal grossProfit)
        => revenue == 0m ? 0m : decimal.Round(grossProfit / revenue * 100m, 2, MidpointRounding.AwayFromZero);
}

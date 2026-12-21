namespace GHOST.Application.Reports;

/// <summary>
/// One line of what the venue earned, exactly as the profit page prints it: the activity, its revenue and the cost of
/// what it sold. The lines come from the server, so the page never adds two reports together to draw them.
/// </summary>
public sealed record ProfitActivityLine(string Key, string Label, decimal Revenue, decimal Cost, decimal Profit);

/// <summary>
/// The activity lines of the profit statement, built once, from the same sale scope the statement itself counts.
/// The arithmetic they are built to hold, on any period, to the piaster:
///   play + films + drinks + products + staff (revenue) - the same lines' cost - discounts - refunds + returnedToStockCost
///   = the statement's gross profit, and gross profit - expenses = net profit.
/// Play time and films are the billed gaming lines split by the play type of the session that earned them (the split
/// ActivityProfitMath already uses for the monthly activity report, so a movie is its own line here too); drinks and
/// products are the product lines split by the section their category belongs to; staff consumption is its own line at
/// the staff price, never folded into the product lines.
/// </summary>
public static class ProfitActivityLines
{
    public const string Play = "play";
    public const string Films = "films";
    public const string Drinks = "drinks";
    public const string Products = "products";
    public const string Staff = "staff";

    /// <summary>The play type whose revenue is a film ticket rather than play time (GHOST.Domain.Enums.PlayType.Movie).</summary>
    public const string MoviePlayType = "Movie";

    public static IReadOnlyList<ProfitActivityLine> Build(
        IReadOnlyList<(string PlayType, decimal Amount)> gaming,
        IReadOnlyList<(bool IsDrink, decimal Revenue, decimal Cost)> products,
        decimal staffRevenue,
        decimal staffCost)
    {
        var play = gaming.Where(g => !string.Equals(g.PlayType, MoviePlayType, StringComparison.Ordinal)).Sum(g => g.Amount);
        var films = gaming.Where(g => string.Equals(g.PlayType, MoviePlayType, StringComparison.Ordinal)).Sum(g => g.Amount);
        var drinks = products.Where(p => p.IsDrink).ToList();
        var other = products.Where(p => !p.IsDrink).ToList();

        var lines = new List<ProfitActivityLine>
        {
            Line(Play, "وقت اللعب", play, 0m),
            Line(Films, "الأفلام", films, 0m),
            Line(Drinks, "المشروبات", drinks.Sum(p => p.Revenue), drinks.Sum(p => p.Cost)),
            Line(Products, "المنتجات", other.Sum(p => p.Revenue), other.Sum(p => p.Cost)),
            Line(Staff, "استهلاك الموظفين", staffRevenue, staffCost),
        };

        // A line with nothing in it is left out, so a quiet day does not print five empty rows.
        return lines.Where(l => l.Revenue != 0m || l.Cost != 0m).ToList();
    }

    private static ProfitActivityLine Line(string key, string label, decimal revenue, decimal cost)
        => new(key, label, revenue, cost, revenue - cost);
}

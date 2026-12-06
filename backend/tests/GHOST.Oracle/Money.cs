namespace GHOST.Oracle;

/// <summary>
/// Money arithmetic as the owner fixed it: money keeps two decimals, unit cost four, an invoice total is a whole
/// number of EGP, and there is one rounding rule everywhere (half away from zero). Written from the rules, not from
/// the application's helpers.
/// </summary>
public static class Money
{
    public const int MoneyDecimals = 2;
    public const int CostDecimals = 4;

    /// <summary>Invoice totals are whole pounds: .50 to .99 goes up, .01 to .49 goes down.</summary>
    public static decimal RoundEgp(decimal value) => decimal.Round(value, 0, MidpointRounding.AwayFromZero);

    public static decimal RoundMoney(decimal value) => decimal.Round(value, MoneyDecimals, MidpointRounding.AwayFromZero);

    public static decimal RoundCost(decimal value) => decimal.Round(value, CostDecimals, MidpointRounding.AwayFromZero);

    public static bool IsWholeEgp(decimal value) => decimal.Truncate(value) == value;

    /// <summary>True when the value needs no rounding at the given number of decimals.</summary>
    public static bool HasAtMost(decimal value, int decimals) => decimal.Round(value, decimals) == value;

    public static bool IsPositive(decimal value) => value > 0m;
}

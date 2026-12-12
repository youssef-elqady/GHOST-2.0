using System.Globalization;

namespace GHOST.Application.Settings;

public enum SettingKind
{
    Integer,
    Money
}

public sealed record SettingDefinition(
    string Key,
    SettingKind Kind,
    decimal Min,
    decimal Max,
    decimal Default,
    string Description);

/// <summary>
/// The only settings the system accepts. Unknown keys are rejected so a typo cannot silently
/// create a setting nothing reads. Money values are whole EGP (SRS BD-13).
/// </summary>
public static class SettingsCatalog
{
    public const string CancelWindowSeconds = "Sessions:CancelWindowSeconds";
    public const string WithdrawalAlertThreshold = "Alerts:WithdrawalAmount";
    public const string CashShortageAlertThreshold = "Alerts:CashShortageAmount";
    public const string DiscountAlertPercent = "Alerts:DiscountPercent";
    public const string CancellationsAlertCount = "Alerts:CancellationsPerShift";
    public const string StocktakeLossAlertValue = "Alerts:StocktakeLossValue";
    public const string PausedSessionMinutes = "Alerts:PausedSessionMinutes";
    public const string MaxProductDiscountPercent = "Sales:MaxProductDiscountPercent";
    public const string MaxGamingDiscountPercent = "Sales:MaxGamingDiscountPercent";
    public const string AllowZeroTotalInvoice = "Sales:AllowZeroTotalInvoice";

    public const string AllowStaffDiscount = "Sales:AllowStaffDiscount";

    /// <summary>
    /// Whether the days of a month that fall before a day rate started are paid on the monthly salary formula. Owner,
    /// 12 Dec 2026: the day-rate person's account is separate from the monthly one, and he has not yet answered what
    /// happens to those days. The default keeps today's behaviour (they are paid); one setting value flips it.
    /// </summary>
    public const string PayDaysBeforeDayRate = "Salary:PayDaysBeforeDayRate";

    private static readonly SettingDefinition[] Definitions =
    [
        new(CancelWindowSeconds, SettingKind.Integer, 0, 3600, 120,
            "Seconds after start during which Staff may cancel a session without Admin."),
        new(WithdrawalAlertThreshold, SettingKind.Money, 1, 1_000_000, 500,
            "Alert when a single withdrawal is at least this amount."),
        new(CashShortageAlertThreshold, SettingKind.Money, 1, 1_000_000, 50,
            "Alert when a closed shift is short by at least this amount."),
        new(DiscountAlertPercent, SettingKind.Integer, 1, 100, 20,
            "Alert when an invoice discount is at least this percent of its subtotal."),
        new(CancellationsAlertCount, SettingKind.Integer, 1, 1000, 3,
            "Alert when one shift cancels at least this many sessions."),
        new(StocktakeLossAlertValue, SettingKind.Money, 1, 10_000_000, 200,
            "Alert when an approved stocktake loses at least this value at cost."),
        new(PausedSessionMinutes, SettingKind.Integer, 1, 1440, 5,
            "Alert when a running session stays paused for more than this many minutes."),
        new(MaxProductDiscountPercent, SettingKind.Integer, 1, 100, 10,
            "Largest discount, in percent of the products on an invoice, that any Admin can give."),
        new(MaxGamingDiscountPercent, SettingKind.Integer, 1, 100, 50,
            "Largest discount, in percent of the gaming time (play hours) on an invoice, that any Admin can give."),
        new(AllowZeroTotalInvoice, SettingKind.Integer, 0, 1, 0,
            "1 lets an Admin discount an invoice down to a zero total. 0 (default) refuses it."),
        new(AllowStaffDiscount, SettingKind.Integer, 0, 1, 0,
            "1 lets Staff apply a discount, up to the same caps as an Admin. 0 (default) keeps discounts Admin-only."),
        new(PayDaysBeforeDayRate, SettingKind.Integer, 0, 1, 1,
            "1 pays the days before a day rate started in the same month on the monthly salary formula. 0 pays nothing for them: a day-rate month is day-rate only.")
    ];

    public static IReadOnlyList<SettingDefinition> All => Definitions;

    public static SettingDefinition? Find(string? key)
        => Definitions.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    /// <summary>Validates a raw value. Returns the normalized text, or an error.</summary>
    public static (string? Value, string? Error) Validate(SettingDefinition definition, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || !decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            return (null, $"{definition.Key} must be a number.");

        if (number != decimal.Truncate(number))
            return (null, $"{definition.Key} must be a whole number.");

        if (number < definition.Min || number > definition.Max)
            return (null, $"{definition.Key} must be between {definition.Min:0} and {definition.Max:0}.");

        return (number.ToString("0", CultureInfo.InvariantCulture), null);
    }
}

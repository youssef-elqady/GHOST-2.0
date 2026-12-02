namespace GHOST.Application.Alerts;

public static class AlertTypes
{
    public const string CashShortage = "CashShortage";
    /// <summary>A shift closed with more cash than expected. Information for the Admin, naming the staff member. No threshold.</summary>
    public const string CashSurplus = "CashSurplus";
    public const string RepeatedCancellations = "RepeatedCancellations";
    public const string LargeDiscount = "LargeDiscount";
    public const string LargeWithdrawal = "LargeWithdrawal";
    public const string StocktakeLoss = "StocktakeLoss";
    public const string BackupFailed = "BackupFailed";
    public const string ExternalBackupFailed = "ExternalBackupFailed";
    public const string OutageReviewPending = "OutageReviewPending";
    public const string OutageAutoClosed = "OutageAutoClosed";

    /// <summary>A sale left a debt of at least the default amount (200). The staff member who made it is named.</summary>
    public const string LargeDebt = "LargeDebt";

    /// <summary>More than three debts were created in one shift (default).</summary>
    public const string ManyDebtsInShift = "ManyDebtsInShift";

    /// <summary>A running session has been paused for longer than the allowed minutes and is still paused. Shown until it resumes or ends.</summary>
    public const string PausedSessionTooLong = "PausedSessionTooLong";

    /// <summary>A session was completed and no invoice (Paid or Refunded) exists for it. Shown until an invoice is issued.</summary>
    public const string CompletedSessionNotInvoiced = "CompletedSessionNotInvoiced";

    /// <summary>A gaming-session invoice was refunded. The session is not invoiced again; the Admin sees it here. Always shown.</summary>
    public const string RefundedSessionInvoice = "RefundedSessionInvoice";

    /// <summary>
    /// A cashier took back their own product invoice (the quick refund, within 5 minutes). Always names who, what and why.
    /// Detail = invoice number, then the items, then the reason, separated by the line character U+2502.
    /// </summary>
    public const string StaffRefund = "StaffRefund";
}

/// <summary>
/// One computed alert. The UI localizes by <see cref="Type"/>; the numbers are in the fields so no text parsing is needed.
/// </summary>
public sealed record AlertDto(
    string Type,
    string Severity,
    DateTimeOffset OccurredAt,
    string EntityType,
    Guid EntityId,
    Guid? StaffUserId,
    string? StaffName,
    decimal Amount,
    decimal Threshold,
    string? Detail);

public sealed record AlertThresholds(
    decimal WithdrawalAmount,
    decimal CashShortageAmount,
    decimal DiscountPercent,
    int CancellationsPerShift,
    decimal StocktakeLossValue,
    int PausedSessionMinutes = 5);

public interface IAlertQueries
{
    Task<IReadOnlyList<AlertDto>> GetAlertsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        AlertThresholds thresholds,
        CancellationToken cancellationToken = default);
}

namespace GHOST.Application.Payables;

/// <summary>One payable as the screen reads it: what he paid, what came back, what is left.</summary>
public sealed record AdminPayableRow(
    Guid Id,
    DateTimeOffset IncurredAt,
    string Reason,
    decimal Amount,
    decimal Settled,
    decimal Remaining,
    Guid? ExpenseEntryId,
    Guid PayerId,
    string PayerName,
    bool IsCancelled);

/// <summary>One repayment, with the cash movement or the treasury draw that carried it.</summary>
public sealed record AdminPayableSettlementRow(
    Guid Id,
    Guid PayableId,
    DateTimeOffset PaidAt,
    decimal Amount,
    Guid? CashTransactionId,
    Guid? DrawId);

/// <summary>The running total for one person the venue owes.</summary>
public sealed record AdminPayablePersonRow(
    Guid PayerId,
    string PayerName,
    decimal Paid,
    decimal Settled,
    decimal Remaining);

/// <summary>
/// The one report the owner asked for: paid, repaid, remaining. A payable whose expense was reversed is cancelled and
/// counts for nothing, which is how reversing an outside expense reduces what the venue owes.
/// </summary>
public sealed record AdminPayablePage(
    IReadOnlyList<AdminPayableRow> Items,
    IReadOnlyList<AdminPayableSettlementRow> Settlements,
    IReadOnlyList<AdminPayablePersonRow> People,
    decimal TotalPaid,
    decimal TotalSettled,
    decimal TotalRemaining);

public interface IAdminPayableQueries
{
    Task<AdminPayablePage> GetAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default);
}

using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// One expense of the shop under a named heading (rent, salaries, utilities, maintenance, supplies or a heading the admin
/// types). Append-only like the cash ledger: a mistake is corrected by a reversal row, never by an update or a delete.
/// An expense paid from the drawer also writes a cash movement, linked here, so the shift close stays exact and the
/// profit statement never counts the same pound twice.
/// </summary>
public sealed class ExpenseEntry : BaseEntity
{
    public const int MaxCategoryLength = 50;
    public const int MaxNoteLength = 500;
    public const int MaxIdempotencyKeyLength = 64;

    public string Category { get; private set; } = string.Empty;

    public decimal Amount { get; private set; }

    public DateTimeOffset PaidAt { get; private set; }

    public MoneySource Source { get; private set; }

    /// <summary>The shift whose drawer paid it; null when it was paid from outside the drawer.</summary>
    public Guid? ShiftId { get; private set; }

    /// <summary>The staff member a salary or advance belongs to; null for rent, utilities and the like.</summary>
    public Guid? StaffUserId { get; private set; }

    /// <summary>The drawer movement this expense produced, when it was paid from the drawer.</summary>
    public Guid? CashTransactionId { get; private set; }

    public string? Note { get; private set; }

    public Guid CreatedById { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    public string? IdempotencyKey { get; private set; }

    /// <summary>How many months this bill covers (electricity, internet). 1 = a one-off. Used only for the approximate spread view; never changes cash or invoices.</summary>
    public int CoveredMonths { get; private set; } = 1;

    /// <summary>
    /// The salary month this payment settles, as its first day; null for every expense that is not a salary payment. The
    /// owner pays after the work (12 Dec 2026), so a payment is counted against the month it settles and the row keeps the
    /// real date and time it was paid in <see cref="PaidAt"/>. The two are never the same field and neither is faked.
    /// </summary>
    public DateOnly? SalaryMonth { get; private set; }

    private ExpenseEntry()
    {
    }

    public bool IsReversal => ReversalOfId is not null;

    public static ExpenseEntry Record(
        string category,
        decimal amount,
        DateTimeOffset paidAt,
        MoneySource source,
        Guid createdById,
        Guid? shiftId = null,
        Guid? staffUserId = null,
        Guid? cashTransactionId = null,
        string? note = null,
        string? idempotencyKey = null,
        int coveredMonths = 1,
        DateOnly? salaryMonth = null)
    {
        var heading = (category ?? string.Empty).Trim();
        if (heading.Length == 0)
            throw new BusinessRuleValidationException("An expense needs a heading.");
        if (heading.Length > MaxCategoryLength)
            throw new BusinessRuleValidationException($"An expense heading cannot exceed {MaxCategoryLength} characters.");
        if (amount <= 0)
            throw new BusinessRuleValidationException("An expense must be greater than zero.");
        if (source == MoneySource.Drawer && shiftId is null)
            throw new BusinessRuleValidationException("An expense paid from the drawer needs the shift it was paid from.");

        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmedNote is { Length: > MaxNoteLength })
            throw new BusinessRuleValidationException($"Note cannot exceed {MaxNoteLength} characters.");

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new BusinessRuleValidationException($"Idempotency key cannot exceed {MaxIdempotencyKeyLength} characters.");
        if (coveredMonths < 1 || coveredMonths > 36)
            throw new BusinessRuleValidationException("Covered months must be between 1 and 36.");
        if (salaryMonth is { } settles && settles.Day != 1)
            throw new BusinessRuleValidationException("The salary month must be the first day of a month.");

        return new ExpenseEntry
        {
            Category = heading,
            Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero),
            PaidAt = paidAt,
            Source = source,
            ShiftId = shiftId,
            StaffUserId = staffUserId,
            CashTransactionId = cashTransactionId,
            Note = trimmedNote,
            CreatedById = createdById,
            IdempotencyKey = key,
            CoveredMonths = coveredMonths,
            SalaryMonth = salaryMonth
        };
    }

    /// <summary>Links the drawer movement this expense produced, so a later reversal knows the cash left the drawer.</summary>
    public void AttachCashTransaction(Guid cashTransactionId)
    {
        if (CashTransactionId is not null)
            throw new BusinessRuleValidationException("This expense already has a drawer movement.");
        CashTransactionId = cashTransactionId;
    }

    /// <summary>
    /// The reversal row. Its ShiftId names the drawer the money actually went back into, which can be a later shift than
    /// the one that paid the expense, and it is null when no cash moved; the row's own ReversalOfId is the link back to
    /// the original, so one row no longer points at two different shifts. Its Note is the reason the reversal was given,
    /// the same string the cash movement and the audit row carry.
    /// </summary>
    public static ExpenseEntry Reverse(
        ExpenseEntry original,
        Guid createdById,
        string? reason = null,
        Guid? cashTransactionId = null,
        Guid? drawerShiftId = null)
    {
        if (original.IsReversal)
            throw new BusinessRuleValidationException("A reversal cannot itself be reversed.");

        return new ExpenseEntry
        {
            Category = original.Category,
            Amount = original.Amount,
            PaidAt = GhostClock.UtcNow,
            Source = original.Source,
            ShiftId = drawerShiftId,
            StaffUserId = original.StaffUserId,
            CashTransactionId = cashTransactionId,
            Note = string.IsNullOrWhiteSpace(reason) ? $"عكس مصروف {original.Id}" : reason.Trim(),
            CreatedById = createdById,
            ReversalOfId = original.Id,
            CoveredMonths = original.CoveredMonths
        };
    }
}

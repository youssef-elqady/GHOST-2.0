using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// What the venue owes the admin for an expense he paid from his own pocket (design 3, approved by the owner on
/// 11 Dec 2026). The payable is written once, beside the expense that caused it; every repayment is its own settlement
/// row, so what he paid, what came back and what is still owed is read from rows that are never rewritten. Nothing here
/// moves cash: a repayment rides the treasury settlement path (TreasuryHandler) like any other settlement, guarded by
/// what the treasury actually holds.
/// </summary>
public sealed class AdminPayable : BaseEntity
{
    public const int MaxReasonLength = 500;
    public const int MaxKeyLength = 64;

    private readonly List<AdminPayableSettlement> _settlements = new();

    public IReadOnlyCollection<AdminPayableSettlement> Settlements => _settlements.AsReadOnly();

    /// <summary>What the venue owes for this payment, in full.</summary>
    public decimal Amount { get; private set; }

    /// <summary>
    /// What the venue has already repaid. Stored, not summed on read, so the "never repay more than is left" rule is a
    /// database CHECK that still holds when two repayments are saved at the same moment, and so a row-version clash
    /// catches the loser instead of letting it overwrite the first one.
    /// </summary>
    public decimal SettledAmount { get; private set; }

    /// <summary>What he paid for, in his own words: the expense note, or its heading when no note was typed.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>The expense he paid from his pocket; null for a payable recorded on its own.</summary>
    public Guid? ExpenseEntryId { get; private set; }

    public DateTimeOffset IncurredAt { get; private set; }

    /// <summary>The admin the venue owes: the person whose pocket paid.</summary>
    public Guid CreatedById { get; private set; }

    public string? IdempotencyKey { get; private set; }

    public decimal Remaining => Amount - SettledAmount;

    public bool IsSettled => Remaining == 0m;

    private AdminPayable()
    {
    }

    public static AdminPayable Create(
        decimal amount,
        string reason,
        DateTimeOffset incurredAt,
        Guid createdById,
        Guid? expenseEntryId = null,
        string? idempotencyKey = null)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("A payable must be greater than zero with at most two decimal places.");

        var text = (reason ?? string.Empty).Trim();
        if (text.Length == 0)
            throw new BusinessRuleValidationException("A payable needs a reason.");
        if (text.Length > MaxReasonLength)
            throw new BusinessRuleValidationException($"A payable reason cannot exceed {MaxReasonLength} characters.");
        if (createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxKeyLength })
            throw new BusinessRuleValidationException($"The idempotency key cannot exceed {MaxKeyLength} characters.");

        return new AdminPayable
        {
            Amount = amount,
            SettledAmount = 0m,
            Reason = text,
            ExpenseEntryId = expenseEntryId,
            IncurredAt = incurredAt,
            CreatedById = createdById,
            IdempotencyKey = key
        };
    }

    /// <summary>
    /// One repayment: never above what is left, and it always names where the cash actually came from - a drawer movement
    /// while a shift is open, or the treasury draw that took it off a closed shift after hours. One of the two, never
    /// both and never neither, so a repayment that left no trace of its cash cannot exist.
    /// </summary>
    public AdminPayableSettlement Settle(
        decimal amount,
        Guid? cashTransactionId,
        Guid? drawId,
        DateTimeOffset paidAt,
        string? idempotencyKey = null)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("A repayment must be greater than zero with at most two decimal places.");
        if (amount > Remaining)
            throw new BusinessRuleValidationException(
                $"The amount is more than what is still owed on this payable ({Remaining:N2}).");
        if ((cashTransactionId is null) == (drawId is null))
            throw new BusinessRuleValidationException(
                "A repayment names the drawer movement or the treasury draw it went out with, exactly one of the two.");

        var settlement = new AdminPayableSettlement(Id, amount, cashTransactionId, drawId, paidAt, idempotencyKey);
        _settlements.Add(settlement);
        SettledAmount += amount;
        MarkAsUpdated();
        return settlement;
    }
}

/// <summary>Money the venue paid back to the admin against one payable. Immutable once written.</summary>
public sealed class AdminPayableSettlement
{
    public const int MaxKeyLength = 64;

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid PayableId { get; private set; }

    public decimal Amount { get; private set; }

    /// <summary>The drawer movement, when the repayment went out while a shift was open.</summary>
    public Guid? CashTransactionId { get; private set; }

    /// <summary>The treasury draw, when the repayment came off a closed shift after hours.</summary>
    public Guid? DrawId { get; private set; }

    public DateTimeOffset PaidAt { get; private set; }

    /// <summary>
    /// The key the screen sent with the tap. A double tap carries the same key and must make one repayment, not two:
    /// this is money leaving the treasury, and a retry that paid him twice would be a real loss.
    /// </summary>
    public string? IdempotencyKey { get; private set; }

    private AdminPayableSettlement()
    {
    }

    internal AdminPayableSettlement(
        Guid payableId,
        decimal amount,
        Guid? cashTransactionId,
        Guid? drawId,
        DateTimeOffset paidAt,
        string? idempotencyKey)
    {
        PayableId = payableId;
        Amount = amount;
        CashTransactionId = cashTransactionId;
        DrawId = drawId;
        PaidAt = paidAt;
        IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (IdempotencyKey is { Length: > MaxKeyLength })
            throw new BusinessRuleValidationException($"The idempotency key cannot exceed {MaxKeyLength} characters.");
    }
}

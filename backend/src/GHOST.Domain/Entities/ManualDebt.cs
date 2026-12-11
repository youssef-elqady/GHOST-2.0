using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

public enum ManualDebtStatus { Open = 1, Settled = 2, Reversed = 3, Hidden = 4 }

/// <summary>
/// A debt the Admin writes on any person by name. Recording is ledger-only: no cash moves until a
/// settlement brings money in. Entries are never edited or deleted; a mistake is reversed with a
/// reason, and an entry can be hidden from the lists.
/// </summary>
public sealed class ManualDebt : BaseEntity
{
    public const int MaxNameLength = 100;
    public const int MaxReasonLength = 500;
    public const int MaxKeyLength = 64;

    private readonly List<ManualDebtSettlement> _settlements = new();
    public IReadOnlyCollection<ManualDebtSettlement> Settlements => _settlements.AsReadOnly();

    public string DebtorName { get; private set; } = string.Empty;
    public Guid? CustomerId { get; private set; }
    public Guid? WorkerId { get; private set; }
    public decimal Amount { get; private set; }
    public decimal SettledAmount { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public Guid RecordedById { get; private set; }
    public ManualDebtStatus Status { get; private set; }

    /// <summary>
    /// The key the client sent with the entry (owner's review, 4 Dec 2026). A double tap or a retry carries the same key,
    /// and the same key must make one debt - the settlement path already worked this way.
    /// </summary>
    public string? IdempotencyKey { get; private set; }

    public decimal Remaining => Amount - SettledAmount;

    private ManualDebt() { }

    public static ManualDebt Create(string debtorName, Guid? customerId, Guid? workerId, decimal amount, string reason, Guid recordedById, string? idempotencyKey = null)
    {
        debtorName = debtorName?.Trim() ?? string.Empty;
        if (debtorName.Length == 0)
            throw new BusinessRuleValidationException("The person's name is required.");
        if (debtorName.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The name cannot exceed {MaxNameLength} characters.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("The amount must be greater than zero with at most two decimal places.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleValidationException("A reason is required.");
        reason = reason.Trim();
        if (reason.Length > MaxReasonLength)
            throw new BusinessRuleValidationException($"Reason cannot exceed {MaxReasonLength} characters.");
        if (recordedById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");

        return new ManualDebt
        {
            DebtorName = debtorName, CustomerId = customerId, WorkerId = workerId,
            Amount = amount, SettledAmount = 0m, Reason = reason,
            RecordedById = recordedById, Status = ManualDebtStatus.Open,
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim()
        };
    }

    /// <summary>Money in against this debt. Never above the remaining, only while the debt is open.</summary>
    public ManualDebtSettlement Settle(decimal amount, Guid shiftId, Guid collectedById, string? note, string? idempotencyKey)
    {
        if (shiftId == Guid.Empty)
            throw new BusinessRuleValidationException("The shift is required.");
        return SettleCore(amount, shiftId, null, collectedById, note, idempotencyKey);
    }

    /// <summary>
    /// Money in against this debt that did not go through a drawer: it came into the treasury (owner, 11 Dec 2026).
    /// Used when no shift is open - the father settling what his children took, or any debt paid after hours.
    /// </summary>
    public ManualDebtSettlement SettleFromTreasury(decimal amount, Guid cashInId, Guid collectedById, string? note, string? idempotencyKey)
    {
        if (cashInId == Guid.Empty)
            throw new BusinessRuleValidationException("The treasury cash-in is required.");
        return SettleCore(amount, null, cashInId, collectedById, note, idempotencyKey);
    }

    private ManualDebtSettlement SettleCore(decimal amount, Guid? shiftId, Guid? cashInId, Guid collectedById, string? note, string? idempotencyKey)
    {
        if (Status != ManualDebtStatus.Open)
            throw new BusinessRuleValidationException("This debt is not open for settlement.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("The amount must be greater than zero with at most two decimal places.");
        if (amount > Remaining)
            throw new BusinessRuleValidationException($"The amount is more than what is left on this debt ({Remaining:N2}).");
        if (collectedById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");

        var settlement = new ManualDebtSettlement(Id, amount, shiftId, cashInId, collectedById, note, idempotencyKey);
        _settlements.Add(settlement);
        SettledAmount += amount;
        if (Remaining == 0m) Status = ManualDebtStatus.Settled;
        MarkAsUpdated();
        return settlement;
    }

    /// <summary>Correction path for a debt recorded by mistake. Only before any money came in.</summary>
    public void Reverse(string reason, Guid actorId)
    {
        if (Status != ManualDebtStatus.Open)
            throw new BusinessRuleValidationException("Only an open debt can be reversed.");
        if (SettledAmount > 0)
            throw new BusinessRuleValidationException("A debt that already received money cannot be reversed.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleValidationException("A reason is required.");
        if (actorId == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        Status = ManualDebtStatus.Reversed;
        MarkAsUpdated();
    }

    public void Hide(Guid actorId)
    {
        if (Status == ManualDebtStatus.Reversed)
            throw new BusinessRuleValidationException("A reversed debt is already out of the lists.");
        if (actorId == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        Status = ManualDebtStatus.Hidden;
        MarkAsUpdated();
    }
}

public sealed class ManualDebtSettlement
{
    public const int MaxNoteLength = 300;

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid DebtId { get; private set; }
    public decimal Amount { get; private set; }

    /// <summary>The open drawer the money went into. Null when it came in through the treasury instead.</summary>
    public Guid? ShiftId { get; private set; }

    /// <summary>The treasury cash-in the money came in through, when no shift was open (owner, 11 Dec 2026).</summary>
    public Guid? CashInId { get; private set; }

    public Guid CollectedById { get; private set; }
    public string? Note { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private ManualDebtSettlement() { }

    internal ManualDebtSettlement(Guid debtId, decimal amount, Guid? shiftId, Guid? cashInId, Guid collectedById, string? note, string? idempotencyKey)
    {
        if ((shiftId is null) == (cashInId is null))
            throw new BusinessRuleValidationException("A settlement comes in through a shift or through the treasury, not both and not neither.");

        DebtId = debtId;
        Amount = amount;
        ShiftId = shiftId;
        CashInId = cashInId;
        CollectedById = collectedById;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (Note?.Length > MaxNoteLength)
            throw new BusinessRuleValidationException($"The note cannot exceed {MaxNoteLength} characters.");
        IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        CreatedAt = GhostClock.UtcNow;
    }
}

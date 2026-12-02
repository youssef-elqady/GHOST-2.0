using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// One owner collection from the venue's treasury. Immutable once written. Each part says which
/// shift's cash it came from, so a closed shift's counted cash is never collected twice.
/// </summary>
public sealed class TreasuryDraw : BaseEntity
{
    public const int MaxReasonLength = 500;
    private readonly List<TreasuryDrawPart> _parts = new();

    public IReadOnlyCollection<TreasuryDrawPart> Parts => _parts.AsReadOnly();

    public decimal Amount { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public Guid CollectedById { get; private set; }

    public string? IdempotencyKey { get; private set; }

    private TreasuryDraw() { }

    public static TreasuryDraw Create(Guid collectedById, decimal amount, string reason, string? idempotencyKey)
    {
        if (collectedById == Guid.Empty)
            throw new BusinessRuleValidationException("The collecting user is required.");
        if (amount <= 0)
            throw new BusinessRuleValidationException("Collected amount must be greater than zero.");
        if (decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("Cash amount cannot have more than two decimal places.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleValidationException("A reason is required for OwnerCollection.");
        reason = reason.Trim();
        if (reason.Length > MaxReasonLength)
            throw new BusinessRuleValidationException($"Reason cannot exceed {MaxReasonLength} characters.");

        return new TreasuryDraw
        {
            Amount = amount,
            Reason = reason,
            CollectedById = collectedById,
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim()
        };
    }

    public void AddPart(Guid shiftId, decimal amount, bool shiftWasOpen)
    {
        if (amount <= 0)
            throw new BusinessRuleValidationException("Collected amount must be greater than zero.");
        _parts.Add(new TreasuryDrawPart(Id, shiftId, amount, shiftWasOpen));
    }
}

public sealed class TreasuryDrawPart
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid DrawId { get; private set; }
    public Guid ShiftId { get; private set; }
    public decimal Amount { get; private set; }
    public bool ShiftWasOpen { get; private set; }

    private TreasuryDrawPart() { }

    internal TreasuryDrawPart(Guid drawId, Guid shiftId, decimal amount, bool shiftWasOpen)
    {
        DrawId = drawId;
        ShiftId = shiftId;
        Amount = amount;
        ShiftWasOpen = shiftWasOpen;
    }
}

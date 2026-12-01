using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>Cash a worker took from the drawer. Append-only. The drawer movement itself is the linked CashTransaction.</summary>
public sealed class WorkerWithdrawal : BaseEntity
{
    public const int MaxNoteLength = 300;
    public const int MaxIdempotencyKeyLength = 64;

    public Guid WorkerId { get; private set; }
    public decimal Amount { get; private set; }
    public string? Note { get; private set; }
    public Guid ShiftId { get; private set; }
    public Guid CashTransactionId { get; private set; }
    public Guid? ReversalOfId { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public Guid CreatedById { get; private set; }

    private WorkerWithdrawal()
    {
    }

    public static WorkerWithdrawal Record(Guid workerId, decimal amount, Guid shiftId, Guid cashTransactionId, Guid createdById, string? note, string? idempotencyKey)
    {
        if (workerId == Guid.Empty || shiftId == Guid.Empty || createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The worker, the shift and the acting user are required.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("A withdrawal must be greater than zero with at most two decimal places.");
        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (text is { Length: > MaxNoteLength })
            throw new BusinessRuleValidationException($"The note cannot exceed {MaxNoteLength} characters.");
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new BusinessRuleValidationException($"The idempotency key cannot exceed {MaxIdempotencyKeyLength} characters.");
        return new WorkerWithdrawal
        {
            WorkerId = workerId, Amount = amount, Note = text, ShiftId = shiftId,
            CashTransactionId = cashTransactionId, CreatedById = createdById, IdempotencyKey = key
        };
    }
}

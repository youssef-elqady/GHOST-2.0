using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>Money received later from a customer for the unpaid part of an invoice. Append-only: never edited or deleted.</summary>
public sealed class DebtPayment : BaseEntity
{
    public const int MaxNoteLength = 300;
    public const int MaxIdempotencyKeyLength = 64;

    public Guid SaleId { get; private set; }
    public decimal Amount { get; private set; }
    public Guid ShiftId { get; private set; }
    public Guid CashTransactionId { get; private set; }
    public string? Note { get; private set; }
    public Guid CreatedById { get; private set; }
    public string? IdempotencyKey { get; private set; }

    private DebtPayment()
    {
    }

    public static DebtPayment Record(Guid saleId, decimal amount, Guid shiftId, Guid cashTransactionId, Guid createdById, string? note, string? idempotencyKey)
    {
        if (saleId == Guid.Empty || shiftId == Guid.Empty || createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The invoice, the shift and the acting user are required.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("A debt payment must be greater than zero with at most two decimal places.");
        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (text is { Length: > MaxNoteLength })
            throw new BusinessRuleValidationException($"The note cannot exceed {MaxNoteLength} characters.");
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new BusinessRuleValidationException($"The idempotency key cannot exceed {MaxIdempotencyKeyLength} characters.");
        return new DebtPayment { SaleId = saleId, Amount = amount, ShiftId = shiftId, CashTransactionId = cashTransactionId, Note = text, CreatedById = createdById, IdempotencyKey = key };
    }
}

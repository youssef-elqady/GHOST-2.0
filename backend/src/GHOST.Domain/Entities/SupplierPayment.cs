using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// One payment to a supplier, or its reversal. Append-only: a mistake is corrected by a reversal row that points at the
/// original, never by an update or a delete. The supplier is identified by the same name the receipts carry, so a
/// payment always lands on the account the admin can see on the supplier's page.
/// </summary>
public sealed class SupplierPayment : BaseEntity
{
    public const int MaxSupplierNameLength = 150;
    public const int MaxNoteLength = 500;
    public const int MaxIdempotencyKeyLength = 64;

    public string SupplierName { get; private set; } = string.Empty;

    public decimal Amount { get; private set; }

    public DateTimeOffset PaidAt { get; private set; }

    public MoneySource Source { get; private set; }

    /// <summary>The shift whose drawer paid it; null when the money came from outside the drawer.</summary>
    public Guid? ShiftId { get; private set; }

    /// <summary>The receipt this payment settles, when the admin picked one; null for a payment on account.</summary>
    public Guid? ReceiptId { get; private set; }

    public string? Note { get; private set; }

    public Guid CreatedById { get; private set; }

    /// <summary>Set on a reversal row: the id of the payment it reverses. Null on a real payment.</summary>
    public Guid? ReversalOfId { get; private set; }

    public string? IdempotencyKey { get; private set; }

    private SupplierPayment()
    {
    }

    public bool IsReversal => ReversalOfId is not null;

    public static SupplierPayment Record(
        string supplierName,
        decimal amount,
        DateTimeOffset paidAt,
        MoneySource source,
        Guid createdById,
        Guid? shiftId = null,
        Guid? receiptId = null,
        string? note = null,
        string? idempotencyKey = null)
    {
        var name = (supplierName ?? string.Empty).Trim();
        if (name.Length == 0)
            throw new BusinessRuleValidationException("A payment needs a supplier.");
        if (name.Length > MaxSupplierNameLength)
            throw new BusinessRuleValidationException($"Supplier name cannot exceed {MaxSupplierNameLength} characters.");
        if (amount <= 0)
            throw new BusinessRuleValidationException("A payment must be greater than zero.");
        if (source == MoneySource.Drawer && shiftId is null)
            throw new BusinessRuleValidationException("A drawer payment needs the shift it was paid from.");

        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmedNote is { Length: > MaxNoteLength })
            throw new BusinessRuleValidationException($"Note cannot exceed {MaxNoteLength} characters.");

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new BusinessRuleValidationException($"Idempotency key cannot exceed {MaxIdempotencyKeyLength} characters.");

        return new SupplierPayment
        {
            SupplierName = name,
            Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero),
            PaidAt = paidAt,
            Source = source,
            ShiftId = shiftId,
            ReceiptId = receiptId,
            Note = trimmedNote,
            CreatedById = createdById,
            IdempotencyKey = key
        };
    }

    /// <summary>The row that cancels <paramref name="original"/>; same amount and source so the balance returns exactly.</summary>
    public static SupplierPayment Reverse(SupplierPayment original, Guid createdById, string? reason = null, Guid? shiftId = null)
    {
        if (original.IsReversal)
            throw new BusinessRuleValidationException("A reversal cannot itself be reversed.");

        return new SupplierPayment
        {
            SupplierName = original.SupplierName,
            Amount = original.Amount,
            PaidAt = DateTimeOffset.UtcNow,
            Source = original.Source,
            ShiftId = shiftId ?? original.ShiftId,
            ReceiptId = original.ReceiptId,
            Note = string.IsNullOrWhiteSpace(reason) ? $"عكس دفعة {original.Id}" : reason.Trim(),
            CreatedById = createdById,
            ReversalOfId = original.Id
        };
    }
}

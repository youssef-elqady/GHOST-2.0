using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// A product a staff member took for themselves. Stock drops at the moment it is recorded, the amount is charged to that
/// person at the staff price the admin set (or the normal sale price when none is set), and it is deducted from their salary
/// with the advances. Append-only: a correction is a reversal row.
/// </summary>
public sealed class StaffConsumption : BaseEntity
{
    public const int MaxNoteLength = 300;
    public const int MaxIdempotencyKeyLength = 100;

    public Guid StaffUserId { get; private set; }

    public Guid ProductId { get; private set; }

    public decimal Quantity { get; private set; }

    /// <summary>Price charged per unit: the product's staff price, or its sale price when no staff price is set.</summary>
    public decimal UnitPrice { get; private set; }

    /// <summary>What the goods cost the shop (average cost at the moment they were taken), kept so profit stays honest.</summary>
    public decimal UnitCost { get; private set; }

    public decimal Amount { get; private set; }

    public decimal Cost { get; private set; }

    public DateTimeOffset TakenAt { get; private set; }

    public Guid? ShiftId { get; private set; }

    public string? Note { get; private set; }

    public Guid CreatedById { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    /// <summary>
    /// One key per recorded take, so a double tap or a retried request after a timeout cannot charge the person twice.
    /// Null on rows written before this existed and on reversals.
    /// </summary>
    public string? IdempotencyKey { get; private set; }

    private StaffConsumption()
    {
    }

    public bool IsReversal => ReversalOfId is not null;

    public static StaffConsumption Record(
        Guid staffUserId,
        Guid productId,
        decimal quantity,
        decimal unitPrice,
        decimal unitCost,
        DateTimeOffset takenAt,
        Guid createdById,
        Guid? shiftId = null,
        string? note = null,
        string? idempotencyKey = null)
    {
        if (staffUserId == Guid.Empty)
            throw new BusinessRuleValidationException("A consumption needs a staff member.");
        if (productId == Guid.Empty)
            throw new BusinessRuleValidationException("A consumption needs a product.");
        if (quantity <= 0 || decimal.Round(quantity, 3) != quantity)
            throw new BusinessRuleValidationException("Quantity must be greater than zero with at most three decimal places.");
        if (unitPrice < 0 || unitCost < 0)
            throw new BusinessRuleValidationException("Price and cost cannot be negative.");

        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (trimmed is { Length: > MaxNoteLength })
            throw new BusinessRuleValidationException($"Note cannot exceed {MaxNoteLength} characters.");

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new BusinessRuleValidationException($"The idempotency key cannot exceed {MaxIdempotencyKeyLength} characters.");

        return new StaffConsumption
        {
            IdempotencyKey = key,
            StaffUserId = staffUserId,
            ProductId = productId,
            Quantity = quantity,
            UnitPrice = decimal.Round(unitPrice, 2, MidpointRounding.AwayFromZero),
            UnitCost = decimal.Round(unitCost, 4, MidpointRounding.AwayFromZero),
            Amount = decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero),
            Cost = decimal.Round(quantity * unitCost, 2, MidpointRounding.AwayFromZero),
            TakenAt = takenAt,
            ShiftId = shiftId,
            Note = trimmed,
            CreatedById = createdById
        };
    }

    public static StaffConsumption Reverse(StaffConsumption original, Guid createdById, string? reason = null)
    {
        if (original.IsReversal)
            throw new BusinessRuleValidationException("A reversal cannot itself be reversed.");

        return new StaffConsumption
        {
            StaffUserId = original.StaffUserId,
            ProductId = original.ProductId,
            Quantity = original.Quantity,
            UnitPrice = original.UnitPrice,
            UnitCost = original.UnitCost,
            Amount = original.Amount,
            Cost = original.Cost,
            TakenAt = DateTimeOffset.UtcNow,
            ShiftId = original.ShiftId,
            Note = string.IsNullOrWhiteSpace(reason) ? $"عكس استهلاك {original.Id}" : reason.Trim(),
            CreatedById = createdById,
            ReversalOfId = original.Id
        };
    }
}

using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// A product added to a session while it runs (a drink, a snack). It carries no price and moves no stock:
/// price and stock are applied once, when the session is invoiced, so the item lands on the final bill exactly once.
/// </summary>
public sealed class SessionItem : BaseEntity
{
    public Guid SessionId { get; private set; }

    public Guid ProductId { get; private set; }

    public decimal Quantity { get; private set; }

    public Guid AddedById { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    public Guid? RemovedById { get; private set; }

    public bool IsRemoved => RemovedAt is not null;

    private SessionItem()
    {
    }

    public SessionItem(Guid sessionId, Guid productId, decimal quantity, Guid addedById)
    {
        if (sessionId == Guid.Empty || productId == Guid.Empty || addedById == Guid.Empty)
            throw new BusinessRuleValidationException("Session, product and user are required.");
        if (quantity <= 0 || quantity > 1000 || quantity != decimal.Truncate(quantity))
            throw new BusinessRuleValidationException("Quantity must be a whole number between 1 and 1000.");

        SessionId = sessionId;
        ProductId = productId;
        Quantity = quantity;
        AddedById = addedById;
    }

    public void Remove(Guid userId)
    {
        if (IsRemoved)
            return;
        RemovedAt = DateTimeOffset.UtcNow;
        RemovedById = userId;
        MarkAsUpdated();
    }
}

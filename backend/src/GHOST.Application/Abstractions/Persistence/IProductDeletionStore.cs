using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

/// <summary>
/// Decides whether a product may be deleted at all, and deletes it with its own recipe lines.
/// A product that was sold, has stock history, or is poured into another product's recipe is never deleted:
/// the owner's rule is that those are disabled instead, so no sale or stock record loses the row it points at.
/// </summary>
public interface IProductDeletionStore
{
    /// <summary>The reason this product cannot be deleted, or null when it can.</summary>
    Task<string?> DescribeBlockerAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>Deletes the product and its own recipe lines. Never saves by itself: the unit of work commits.</summary>
    Task DeleteAsync(Guid productId, CancellationToken cancellationToken = default);
}

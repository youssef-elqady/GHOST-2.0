using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;

namespace GHOST.Application.Catalog;

/// <summary>
/// Deletes a product only when nothing in the books points at it. Everything else stays and is disabled instead.
/// </summary>
public sealed class ProductDeletionHandler(
    IProductRepository products,
    IProductDeletionStore deletion,
    IAuditTrail audit,
    IUnitOfWork unitOfWork)
{
    public async Task<Result<Guid>> DeleteAsync(Guid productId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var product = await products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<Guid>.Failure("The product was not found.");

        var blocker = await deletion.DescribeBlockerAsync(productId, cancellationToken);
        if (blocker is not null)
            return Result<Guid>.Failure(blocker);

        try
        {
            await deletion.DeleteAsync(productId, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            // Something else in the books still points at this product (a receipt line, a session item, a special price).
            return Result<Guid>.Failure("This product is used elsewhere in the books, so it cannot be deleted. Disable it instead.");
        }
        audit.Record(
            actorUserId,
            "Product.Deleted",
            "Product",
            productId.ToString(),
            JsonSerializer.Serialize(new { product.Name, product.Category, product.Unit }));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<Guid>.Success(productId);
    }
}

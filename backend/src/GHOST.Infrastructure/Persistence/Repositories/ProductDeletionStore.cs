using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

/// <summary>
/// Answers "may this product be deleted?" from the books themselves: sales, stock movements, and other products'
/// recipes. Deletion removes the product's own recipe lines with it, because those describe only this product.
/// </summary>
public sealed class ProductDeletionStore(GHOSTDbContext db) : IProductDeletionStore
{
    public async Task<string?> DescribeBlockerAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (await db.Set<SaleItem>().AnyAsync(i => i.ProductId == productId, cancellationToken))
            return "This product was sold, so it cannot be deleted. Disable it instead.";
        if (await db.StockMovements.AnyAsync(m => m.ProductId == productId, cancellationToken))
            return "This product has stock history, so it cannot be deleted. Disable it instead.";
        if (await db.RecipeLines.AnyAsync(l => l.IngredientId == productId, cancellationToken))
            return "This product is used in a recipe, so it cannot be deleted.";
        return null;
    }

    public async Task DeleteAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var lines = await db.RecipeLines.Where(l => l.ProductId == productId).ToListAsync(cancellationToken);
        if (lines.Count > 0) db.RecipeLines.RemoveRange(lines);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);
        if (product is not null) db.Products.Remove(product);
    }
}

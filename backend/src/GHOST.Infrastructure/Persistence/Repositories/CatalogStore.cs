using GHOST.Application.Catalog;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class CatalogStore : ICatalogStore
{
    private readonly GHOSTDbContext _db;
    public CatalogStore(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<ProductCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        => await _db.ProductCategories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(cancellationToken);

    public Task<ProductCategory?> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.ProductCategories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<ProductCategory?> FindCategoryByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
        => _db.ProductCategories.AsNoTracking().FirstOrDefaultAsync(c => c.NormalizedName == normalizedName, cancellationToken);

    public async Task AddCategoryAsync(ProductCategory category, CancellationToken cancellationToken = default)
        => await _db.ProductCategories.AddAsync(category, cancellationToken);

    public void RemoveCategory(ProductCategory category) => _db.ProductCategories.Remove(category);

    public async Task<IReadOnlyList<Product>> ProductsInCategoryAsync(string name, CancellationToken cancellationToken = default)
    {
        var folded = NameNormalizer.Fold(name);
        // The menu is small (tens of rows). Folding in memory keeps Arabic letter variants matching without a SQL function.
        var all = await _db.Products.Where(p => p.Category != null && !p.IsIngredient).ToListAsync(cancellationToken);
        return all.Where(p => NameNormalizer.Fold(p.Category) == folded).ToList();
    }

    public async Task<IReadOnlyList<RecipeLine>> GetRecipeAsync(Guid productId, CancellationToken cancellationToken = default)
        => await _db.RecipeLines.Where(l => l.ProductId == productId && l.IsActive).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RecipeLine>> GetRecipeIncludingInactiveAsync(Guid productId, CancellationToken cancellationToken = default)
        => await _db.RecipeLines.Where(l => l.ProductId == productId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RecipeLine>> GetRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
        => await _db.RecipeLines.AsNoTracking().Where(l => productIds.Contains(l.ProductId) && l.IsActive).ToListAsync(cancellationToken);

    /// <summary>Only recipes the venue approved deduct stock on a real sale (owner, 6 Dec 2026): a draft deducts nothing.</summary>
    public async Task<IReadOnlyList<RecipeLine>> GetApprovedRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
        => await _db.RecipeLines.AsNoTracking()
            .Where(l => productIds.Contains(l.ProductId) && l.IsActive)
            .Join(
                _db.Products.AsNoTracking().Where(p => p.RecipeStatus == GHOST.Domain.Enums.RecipeStatus.Approved),
                l => l.ProductId,
                p => p.Id,
                (l, p) => l)
            .ToListAsync(cancellationToken);

    public async Task AddRecipeLineAsync(RecipeLine line, CancellationToken cancellationToken = default)
        => await _db.RecipeLines.AddAsync(line, cancellationToken);

    public void RemoveRecipeLine(RecipeLine line) => _db.RecipeLines.Remove(line);
}

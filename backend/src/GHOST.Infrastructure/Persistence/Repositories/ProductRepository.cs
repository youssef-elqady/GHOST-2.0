using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class ProductRepository : IProductRepository
{
    private readonly GHOSTDbContext _db;

    public ProductRepository(GHOSTDbContext db) => _db = db;

    public Task<Product?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.Products.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default)
        => _db.Products.FirstOrDefaultAsync(p => p.Barcode == barcode, cancellationToken);

    public Task<bool> BarcodeExistsAsync(string barcode, CancellationToken cancellationToken = default)
        => _db.Products.AnyAsync(p => p.Barcode == barcode, cancellationToken);

    /// <summary>
    /// The item that already carries this folded name (DEF-1, 20 Dec 2026). The menu is hundreds of rows, so the fold runs in
    /// memory: it keeps Arabic letter variants, spacing and Arabic-Indic digits matching without a SQL function, the same way
    /// CatalogStore matches category names. The database's own guarantee is a unique index on a stored folded name.
    /// </summary>
    public async Task<Product?> FindByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(normalizedName)) return null;
        var all = await _db.Products.AsNoTracking().ToListAsync(cancellationToken);
        return all.FirstOrDefault(p => GHOST.Domain.Common.NameNormalizer.Fold(p.Name) == normalizedName);
    }

    public async Task<IReadOnlyList<Product>> ListAsync(
        ProductStatus? status,
        string? search,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Products.AsNoTracking().AsQueryable();

        if (status is not null)
            query = query.Where(p => p.Status == status);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(p => p.Name.Contains(term) || p.Barcode == term || p.Sku == term);
        }

        return await query.OrderBy(p => p.Name).Take(500).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<StockMovement>> GetMovementsAsync(
        Guid productId,
        int take,
        CancellationToken cancellationToken = default)
    {
        return await _db.StockMovements
            .AsNoTracking()
            .Where(m => m.ProductId == productId)
            .OrderByDescending(m => m.CreatedAt)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<StockMovement>> GetMovementsBySourceAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default)
        => await _db.StockMovements.Where(m => m.SourceType == sourceType && m.SourceId == sourceId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
        => await _db.Products.Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(
        IReadOnlyCollection<Guid> movementIds, CancellationToken cancellationToken = default)
    {
        if (movementIds.Count == 0) return new Dictionary<Guid, decimal>();
        var corrections = await _db.StockMovements.AsNoTracking()
            .Where(m => m.Type == StockMovementType.IntakeCorrection && m.SourceType == "StockMovement"
                && m.SourceId != null && movementIds.Contains(m.SourceId.Value))
            .Select(m => new { OriginalId = m.SourceId!.Value, m.QtyDelta })
            .ToListAsync(cancellationToken);
        return corrections.GroupBy(m => m.OriginalId).ToDictionary(g => g.Key, g => -g.Sum(m => m.QtyDelta));
    }

    public async Task AddAsync(Product product, CancellationToken cancellationToken = default)
        => await _db.Products.AddAsync(product, cancellationToken);
}

using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Application.Abstractions.Persistence;

public interface IProductRepository
{
    Task<Product?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);

    Task<bool> BarcodeExistsAsync(string barcode, CancellationToken cancellationToken = default);

    /// <summary>The item whose name folds onto this one, if any: the same item, not a second row with its own price and stock.
    /// A store that can look names up overrides this; the in-memory doubles used by unrelated tests need not.</summary>
    Task<Product?> FindByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
        => Task.FromResult<Product?>(null);

    Task<IReadOnlyList<Product>> ListAsync(
        ProductStatus? status,
        string? search,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockMovement>> GetMovementsAsync(
        Guid productId,
        int take,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(
        IReadOnlyCollection<Guid> movementIds, CancellationToken cancellationToken = default);

    /// <summary>The stock movements one source (a sale, a staff drink) caused, so a reversal can put back exactly what was taken.</summary>
    Task<IReadOnlyList<StockMovement>> GetMovementsBySourceAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<StockMovement>>(Array.Empty<StockMovement>());

    Task AddAsync(Product product, CancellationToken cancellationToken = default);
}

/// <summary>
/// One item, one row (DEF-1, 20 Dec 2026): the name a caller is about to store is compared with the names the venue already
/// has, folded the way the rest of the system folds them (case, spacing, Arabic letter variants, Arabic-Indic digits).
/// The refusal carries the name of the item that exists, so the cashier picks it from the list instead of adding a second
/// row that would split the item's price and its stock. This is the application rule; the database's own guarantee is a
/// separate index on the folded name.
/// </summary>
public static class ProductNameLookup
{
    public static async Task<string?> ExistingNameErrorAsync(
        this IProductRepository products,
        string? name,
        Guid? exceptProductId = null,
        CancellationToken cancellationToken = default)
    {
        var folded = GHOST.Domain.Common.NameNormalizer.Fold(name);
        // A name with nothing in it is refused by the entity itself, with its own message.
        if (folded.Length == 0) return null;
        var existing = await products.FindByNormalizedNameAsync(folded, cancellationToken);
        if (existing is null || existing.Id == exceptProductId) return null;
        return $"An item with this name already exists: {existing.Name}. Pick it from the list instead of adding it again.";
    }
}

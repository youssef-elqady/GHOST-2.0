using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Application.Abstractions.Persistence;

public interface IProductRepository
{
    Task<Product?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default);

    Task<bool> BarcodeExistsAsync(string barcode, CancellationToken cancellationToken = default);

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

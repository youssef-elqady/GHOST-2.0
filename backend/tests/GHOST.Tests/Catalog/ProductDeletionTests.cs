using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Catalog;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Catalog;

/// <summary>
/// Proof for the owner's rule (3 Dec 2026): a product may be deleted only when it was never sold, has no stock
/// history and is not used by a recipe. Everything else is disabled, never deleted, so the books stay true.
/// </summary>
public sealed class ProductDeletionTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Products : IProductRepository
    {
        public Dictionary<Guid, Product> Map = new();
        public List<Product> Removed = new();
        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Product>>(ids.Where(Map.ContainsKey).Select(i => Map[i]).ToList());
        public Task<Product?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Map.GetValueOrDefault(id));
        public Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string barcode, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(ProductStatus? status, string? search, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Product>>(Map.Values.ToList());
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, int take, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StockMovement>>(new List<StockMovement>());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product product, CancellationToken ct = default) { Map[product.Id] = product; return Task.CompletedTask; }
        public void Remove(Product product) { Removed.Add(product); Map.Remove(product.Id); }
    }

    private sealed class Store(Products products) : IProductDeletionStore
    {
        public string? Blocker;
        public bool Deleted;
        public Task<string?> DescribeBlockerAsync(Guid productId, CancellationToken ct = default) => Task.FromResult(Blocker);
        public Task DeleteAsync(Guid productId, CancellationToken ct = default)
        {
            Deleted = true;
            if (products.Map.Remove(productId, out var row)) products.Removed.Add(row);
            return Task.CompletedTask;
        }
    }

    private sealed class Audit : IAuditTrail
    {
        public List<string> Actions = new();
        public void Record(Guid userId, string action, string entityType, string entityId, string? details = null)
            => Actions.Add(action);
    }

    private sealed class Uow : IUnitOfWork
    {
        public int Saves;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) { Saves++; return Task.FromResult(1); }
    }

    private static Product ProductNamed(string name)
        => Product.CreateActive(name, null, null, "حلويات", "قطعة", 30m, Admin);

    private static (ProductDeletionHandler handler, Products products, Store store, Audit audit) Build(Product? product)
    {
        var products = new Products();
        if (product is not null) products.Map[product.Id] = product;
        var store = new Store(products);
        var audit = new Audit();
        return (new ProductDeletionHandler(products, store, audit, new Uow()), products, store, audit);
    }

    [Fact]
    public async Task A_product_that_was_never_sold_and_has_no_history_is_deleted()
    {
        var product = ProductNamed("طاجن نوتيلا");
        var (handler, products, store, audit) = Build(product);

        var result = await handler.DeleteAsync(product.Id, Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.True(store.Deleted);
        Assert.Empty(products.Map);
        Assert.Contains("Product.Deleted", audit.Actions);
    }

    [Fact]
    public async Task A_product_that_was_sold_is_refused_and_stays()
    {
        var product = ProductNamed("كولا");
        var (handler, products, _, _) = Build(product);
        // The store is what knows about sales; it reports the blocker.
        var store = new Store(products) { Blocker = "This product was sold, so it cannot be deleted. Disable it instead." };
        var handlerWithBlocker = new ProductDeletionHandler(products, store, new Audit(), new Uow());

        var result = await handlerWithBlocker.DeleteAsync(product.Id, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("was sold", result.Error!);
        Assert.False(store.Deleted);
        Assert.Single(products.Map);
    }

    [Fact]
    public async Task A_product_with_stock_history_is_refused_and_stays()
    {
        var product = ProductNamed("كولا");
        var (_, products, _, _) = Build(product);
        var store = new Store(products) { Blocker = "This product has stock history, so it cannot be deleted. Disable it instead." };

        var result = await new ProductDeletionHandler(products, store, new Audit(), new Uow()).DeleteAsync(product.Id, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("stock history", result.Error!);
        Assert.False(store.Deleted);
    }

    [Fact]
    public async Task A_product_used_by_a_recipe_is_refused_and_stays()
    {
        var product = ProductNamed("سفن أب");
        var (_, products, _, _) = Build(product);
        var store = new Store(products) { Blocker = "This product is used in a recipe, so it cannot be deleted." };

        var result = await new ProductDeletionHandler(products, store, new Audit(), new Uow()).DeleteAsync(product.Id, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("used in a recipe", result.Error!);
        Assert.False(store.Deleted);
    }

    [Fact]
    public async Task An_unknown_product_is_a_plain_failure()
    {
        var (handler, _, store, _) = Build(null);
        var result = await handler.DeleteAsync(Guid.NewGuid(), Admin);
        Assert.False(result.IsSuccess);
        Assert.False(store.Deleted);
    }
}

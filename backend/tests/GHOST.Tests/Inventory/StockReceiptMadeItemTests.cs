using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Catalog;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

/// <summary>
/// The owner's question on 3 Dec 2026 (stock intake screen): "how can a made drink be receivable?".
/// A drink that is prepared from a recipe never enters stock as a whole; its ingredients do.
/// </summary>
public sealed class StockReceiptMadeItemTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class FakeReceipts : IStockReceiptRepository
    {
        public List<StockReceipt> Saved { get; } = new();
        public List<StockReceipt> Pending { get; } = new();
        public Task<StockReceipt?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Saved.FirstOrDefault(r => r.Id == id));
        public Task<IReadOnlyList<StockReceipt>> ListAsync(StockReceiptStatus? status, Guid? createdById, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StockReceipt>>(Saved.ToList());
        public Task<StockReceipt?> GetByIdempotencyKeyAsync(Guid createdById, string key, CancellationToken ct = default)
            => Task.FromResult(Saved.FirstOrDefault(r => r.CreatedById == createdById && r.IdempotencyKey == key));
        public Task AddAsync(StockReceipt receipt, CancellationToken ct = default) { Pending.Add(receipt); return Task.CompletedTask; }
        // These fakes hold receipts only: no supplier payment is ever linked to them, so the live net is always zero.
        public Task<decimal> NetLivePaymentsOnReceiptAsync(Guid receiptId, CancellationToken ct = default) => Task.FromResult(0m);
    }

    private sealed class FakeUnitOfWork(FakeReceipts receipts) : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            receipts.Saved.AddRange(receipts.Pending);
            receipts.Pending.Clear();
            return Task.FromResult(1);
        }
    }

    private sealed class FakeShifts(Shift shift) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(shift);
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(shift);
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(new[] { shift });
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid staffId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(new[] { shift });
        public Task<bool> HandoverExistsAsync(Guid shiftId, Guid handoverToUserId, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeProducts(params Product[] products) : IProductRepository
    {
        public Task<Product?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(products.FirstOrDefault(p => p.Id == id));
        public Task<Product?> GetByBarcodeAsync(string b, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string b, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(ProductStatus? s, string? q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(products);
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid id, int take, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StockMovement>>(Array.Empty<StockMovement>());
        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(products.Where(p => ids.Contains(p.Id)).ToList());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product p, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) { }
    }

    /// <summary>Only the recipe lookup is needed here; the rest of the catalog is out of scope.</summary>
    private sealed class Recipes(params (Guid ProductId, Guid IngredientId)[] lines) : ICatalogStore
    {
        public Task<IReadOnlyList<RecipeLine>> GetRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(lines.Where(l => productIds.Contains(l.ProductId))
                .Select(l => RecipeLine.Create(l.ProductId, l.IngredientId, 1m)).ToList());
        public Task<IReadOnlyList<RecipeLine>> GetApprovedRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
            => throw new NotSupportedException(); // the receipt path asks whether a recipe exists, never whether it is approved
        public Task<IReadOnlyList<RecipeLine>> GetRecipeAsync(Guid productId, CancellationToken ct = default)
            => GetRecipesAsync(new[] { productId }, ct);
        public Task<IReadOnlyList<RecipeLine>> GetRecipeIncludingInactiveAsync(Guid productId, CancellationToken ct = default)
            => GetRecipesAsync(new[] { productId }, ct);
        public Task<IReadOnlyList<ProductCategory>> ListCategoriesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProductCategory?> GetCategoryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProductCategory?> FindCategoryByNormalizedNameAsync(string n, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddCategoryAsync(ProductCategory c, CancellationToken ct = default) => throw new NotSupportedException();
        public void RemoveCategory(ProductCategory c) => throw new NotSupportedException();
        public Task<IReadOnlyList<Product>> ProductsInCategoryAsync(string n, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddRecipeLineAsync(RecipeLine l, CancellationToken ct = default) => throw new NotSupportedException();
        public void RemoveRecipeLine(RecipeLine l) => throw new NotSupportedException();
    }

    private static (StockReceiptHandler Handler, FakeReceipts Receipts, Shift Shift, Product Drink, Product Water) Build()
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 500m);
        var drink = Product.CreateActive("آيس كوفي", null, null, "مشروبات باردة", "كوب", 45m, Admin);
        var water = Product.CreateActive("مياه", null, null, "مياه", "زجاجة", 10m, Admin);
        var receipts = new FakeReceipts();
        var catalog = new Recipes((drink.Id, Guid.NewGuid()));
        var handler = new StockReceiptHandler(receipts, new FakeProducts(drink, water), new FakeShifts(shift),
            new FakeUnitOfWork(receipts), new NoAudit(), StockGates.Open, null, catalog);
        return (handler, receipts, shift, drink, water);
    }

    [Fact]
    public async Task A_drink_made_from_a_recipe_cannot_be_received_into_stock()
    {
        var (handler, receipts, shift, drink, _) = Build();

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(drink.Id, 5, 10m, null) }, OnCredit: true));

        Assert.False(result.IsSuccess);
        Assert.Contains("prepared from its recipe", result.Error);
        Assert.Empty(receipts.Saved);
        Assert.Equal(0m, drink.StockQuantity);
    }

    [Fact]
    public async Task A_plain_stock_item_is_still_received()
    {
        var (handler, receipts, shift, _, water) = Build();

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(water.Id, 5, 3m, null) }, OnCredit: true));

        Assert.True(result.IsSuccess);
        Assert.Single(receipts.Saved);
        Assert.Equal(5m, water.StockQuantity);
    }
}

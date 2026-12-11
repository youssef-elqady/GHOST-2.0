using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Debts;

/// <summary>
/// The by-name screen is read by the Admin, so a goods line has to say what was taken, not the product's id
/// (main, 11 Dec 2026 - the first version printed the GUID).
/// </summary>
public sealed class PersonTakeDetailNamesGoodsTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    private sealed class Products(params Product[] items) : IProductRepository
    {
        public Task<Product?> GetAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(items.FirstOrDefault(p => p.Id == id));
        public Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken cancellationToken = default)
            => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string barcode, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(GHOST.Domain.Enums.ProductStatus? status, string? search, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Product>>(items);
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, int take, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StockMovement>>(Array.Empty<StockMovement>());
        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Product>>(items.Where(p => ids.Contains(p.Id)).ToList());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> movementIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product product, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static ManualDebtsHandler Handler(GHOSTDbContext db, IProductRepository products) => new(
        new ManualDebtRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
        new CustomerStore(db), new WorkerStore(db), new TreasuryRepository(db), products);

    [Fact]
    public async Task A_goods_line_names_the_product_the_person_took()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);

        var product = Product.CreateActive("شيبسي", null, null, "سناكس", "كيس", 15m, Admin);
        await db.Products.AddAsync(product);
        var customer = Customer.Create("رضا", null, Admin);
        await db.Customers.AddAsync(customer);
        var debt = ManualDebt.Create("رضا", customer.Id, null, 30m, "بضاعة من الرف", Admin);
        await db.Set<ManualDebt>().AddAsync(debt);
        await db.Set<StaffConsumption>().AddAsync(StaffConsumption.RecordForPerson(
            debt.Id, product.Id, 2m, 15m, 9m, DateTimeOffset.UtcNow, Admin));
        await db.SaveChangesAsync();

        var result = await Handler(db, new Products(product)).GetPersonDetailAsync(customer.Id);

        Assert.True(result.IsSuccess, result.Error);
        var line = Assert.Single(result.Value!.Lines);
        var item = Assert.Single(line.Items);
        Assert.Contains("شيبسي", item);
        Assert.DoesNotContain(product.Id.ToString(), item);
        Assert.Equal(30m, result.Value.Total);
        Assert.Equal(30m, result.Value.Remaining);
    }

    [Fact]
    public async Task A_product_that_is_gone_is_named_as_a_missing_product_not_as_an_id()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);

        var product = Product.CreateActive("عصير", null, null, "مشروبات", "علبة", 10m, Admin);
        var customer = Customer.Create("سيد", null, Admin);
        await db.Customers.AddAsync(customer);
        var debt = ManualDebt.Create("سيد", customer.Id, null, 10m, "بضاعة من الرف", Admin);
        await db.Set<ManualDebt>().AddAsync(debt);
        await db.Set<StaffConsumption>().AddAsync(StaffConsumption.RecordForPerson(
            debt.Id, product.Id, 1m, 10m, 6m, DateTimeOffset.UtcNow, Admin));
        await db.SaveChangesAsync();

        var result = await Handler(db, new Products()).GetPersonDetailAsync(customer.Id);

        Assert.True(result.IsSuccess, result.Error);
        var item = Assert.Single(Assert.Single(result.Value!.Lines).Items);
        Assert.Contains("صنف محذوف", item);
        Assert.DoesNotContain(product.Id.ToString(), item);
    }
}

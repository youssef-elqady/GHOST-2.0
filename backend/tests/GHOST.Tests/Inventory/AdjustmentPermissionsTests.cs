using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Owner, 8 Dec 2026 (option B): a manual adjustment is the Admin's correction of the count, while waste and expiry are
/// what staff record when something happens to the goods. The rule is enforced in the handler, so a staff token cannot
/// reach a type the screen does not offer, and the refusal says what to do instead.
/// </summary>
public sealed class AdjustmentPermissionsTests
{
    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }

    private sealed class Uow(GHOSTDbContext db) : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
    }

    private static async Task<(InventoryHandler Handler, Product Product)> Build()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var admin = Guid.NewGuid();
        var product = Product.CreateActive("سفن أب", null, null, "مشروبات غازية", "كانز", 15m, admin, trackStock: true);
        product.ApplyMovement(StockMovementType.Purchase, 20m, admin, "opening", unitCost: 7m);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return (new InventoryHandler(new ProductRepository(db), new Uow(db), new Audit(), StockGates.Open, catalog: new CatalogStore(db)), product);
    }

    private static AdjustStockCommand Command(Product product, Guid actor, StockMovementType type, decimal quantity) =>
        new(product.Id, actor, null, type, quantity, null, "test");

    [Fact]
    public async Task Staff_cannot_record_a_manual_adjustment_and_the_stock_does_not_move()
    {
        var (handler, product) = await Build();

        var result = await handler.AdjustStockAsync(Command(product, Guid.NewGuid(), StockMovementType.ManualAdjustment, 2m), actorIsAdmin: false);

        Assert.False(result.IsSuccess);
        // The sentence has to point somewhere: waste or expired, or the Admin.
        Assert.Contains("Admin's correction", result.Error);
        Assert.Contains("waste or expired", result.Error);
        Assert.Equal(20m, product.StockQuantity);
    }

    [Theory]
    [InlineData(StockMovementType.Waste)]
    [InlineData(StockMovementType.Expired)]
    public async Task Staff_record_waste_and_expiry_as_before(StockMovementType type)
    {
        var (handler, product) = await Build();

        var result = await handler.AdjustStockAsync(Command(product, Guid.NewGuid(), type, 3m), actorIsAdmin: false);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(17m, product.StockQuantity);
        Assert.Equal(type.ToString(), result.Value!.Type);
    }

    [Fact]
    public async Task The_admin_records_the_manual_adjustment_himself()
    {
        var (handler, product) = await Build();

        var result = await handler.AdjustStockAsync(Command(product, Guid.NewGuid(), StockMovementType.ManualAdjustment, 2m), actorIsAdmin: true);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(18m, product.StockQuantity);
    }
}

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
/// Owner, 6 Dec 2026: a ready product warns "قليل في المخزون" when its stock drops below its threshold, 10 by default,
/// and the Admin may change that number per product. The change is audited and never breaks the warning band.
/// </summary>
public sealed class StockThresholdTests
{
    private sealed class Audit : IAuditTrail
    {
        public List<string> Actions { get; } = new();
        public void Record(Guid actor, string action, string type, string id, string? json = null) => Actions.Add(action);
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private static async Task<(GHOSTDbContext db, InventoryHandler handler, Product can, Audit audit)> Build(decimal openingStock)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var admin = Guid.NewGuid();
        var can = Product.CreateActive("سفن أب", null, null, "مشروبات غازية", "كانز", 15m, admin, trackStock: true);
        if (openingStock > 0) can.ApplyMovement(StockMovementType.Purchase, openingStock, admin, "opening", unitCost: 7m);
        db.Products.Add(can);
        await db.SaveChangesAsync();
        var audit = new Audit();
        return (db, new InventoryHandler(new ProductRepository(db), new Uow(), audit, StockGates.Open, catalog: new CatalogStore(db)), can, audit);
    }

    [Fact]
    public async Task A_new_product_warns_below_ten_by_default()
    {
        var (db, _, can, _) = await Build(0);
        await using var _db = db;

        // The domain default the owner asked for: fewer than 10 units is "قليل في المخزون".
        Assert.Equal(10m, can.MinStock);
        Assert.Equal(StockLevel.Critical, can.StockLevel);
    }

    [Fact]
    public async Task The_admin_sets_the_threshold_per_product_and_the_change_is_audited()
    {
        var (db, handler, can, audit) = await Build(12);
        await using var _db = db;
        Assert.Equal(StockLevel.Low, can.StockLevel); // 12 is under the wide early-warning band, not under 10

        var result = await handler.SetStockThresholdAsync(can.Id, 15m, Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(15m, can.MinStock);
        Assert.True(can.WarningStock >= can.MinStock, "the warning band never sits below the critical line");
        Assert.Equal(StockLevel.Critical, can.StockLevel); // 12 is now below the number he set
        Assert.Contains("Product.StockThresholdSet", audit.Actions);
    }

    [Fact]
    public async Task A_negative_threshold_is_refused()
    {
        var (db, handler, can, _) = await Build(5);
        await using var _db = db;

        var result = await handler.SetStockThresholdAsync(can.Id, -1m, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Equal(10m, can.MinStock);
    }
}

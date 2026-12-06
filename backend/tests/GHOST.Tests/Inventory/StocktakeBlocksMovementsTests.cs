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
/// Owner, 6 Dec 2026 (option A): while a stocktake is open no stock moves. Staff get a clear Arabic message telling them to finish
/// or cancel the count. Nothing is queued or back-dated, so a sale cannot be deducted twice.
/// </summary>
public sealed class StocktakeBlocksMovementsTests
{
    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }

    private sealed class Uow(GHOSTDbContext db) : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
    }

    private static async Task<(GHOSTDbContext db, InventoryHandler handler, Product can, Guid admin)> Build()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var admin = Guid.NewGuid();
        var can = Product.CreateActive("سفن أب", null, null, "مشروبات غازية", "كانز", 15m, admin, trackStock: true);
        can.ApplyMovement(StockMovementType.Purchase, 20m, admin, "opening", unitCost: 7m);
        db.Products.Add(can);
        await db.SaveChangesAsync();
        var handler = new InventoryHandler(new ProductRepository(db), new Uow(db), new Audit(), catalog: new CatalogStore(db),
            stocktakeGuard: new StocktakeOpenGuard(db));
        return (db, handler, can, admin);
    }

    private static AdjustStockCommand Waste(Product p, Guid actor) =>
        new(p.Id, actor, null, StockMovementType.Waste, 1m, null, "test");

    [Fact]
    public async Task While_a_count_is_open_a_stock_movement_is_refused_with_the_arabic_message_and_stock_is_unchanged()
    {
        var (db, handler, can, admin) = await Build();
        await using var _db = db;
        db.Stocktakes.Add(Stocktake.Start(admin, new[] { can }));
        await db.SaveChangesAsync();

        var result = await handler.AdjustStockAsync(Waste(can, admin), actorIsAdmin: true);

        Assert.False(result.IsSuccess);
        Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        Assert.Contains("الجرد", result.Error);
        Assert.Equal(20m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == can.Id)).StockQuantity);
    }

    [Fact]
    public async Task With_no_open_count_the_same_movement_goes_through()
    {
        var (db, handler, can, admin) = await Build();
        await using var _db = db;

        var result = await handler.AdjustStockAsync(Waste(can, admin), actorIsAdmin: true);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(19m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == can.Id)).StockQuantity);
    }

    [Fact]
    public async Task Once_the_count_is_submitted_movements_flow_again_and_approval_applies_only_the_difference()
    {
        var (db, handler, can, admin) = await Build();
        await using var _db = db;
        var count = Stocktake.Start(admin, new[] { can });
        db.Stocktakes.Add(count);
        await db.SaveChangesAsync();
        count.RecordCounts(new Dictionary<Guid, decimal> { [can.Id] = 18m }); // system said 20, shelf has 18
        count.Submit();
        await db.SaveChangesAsync();

        var sale = await handler.AdjustStockAsync(Waste(can, admin), actorIsAdmin: true);
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(19m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == can.Id)).StockQuantity);

        var live = await db.Products.SingleAsync(p => p.Id == can.Id);
        count.Approve(admin, null, new Dictionary<Guid, Product> { [can.Id] = live });
        // 19 after the movement plus the counted difference of -2: 17, i.e. the 18 on the shelf minus the one that went after the count.
        Assert.Equal(17m, live.StockQuantity);
    }
}

using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

public sealed class CorrectedMovementReadTests
{
    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }
    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => throw new InvalidOperationException("Read must not save");
    }

    [Fact]
    public async Task OriginalIntake_ShowsAllCorrections_EvenOutsideMovementPage()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var actor = Guid.NewGuid();
        var product = Product.CreateActive("Cola", null, null, "Drinks", "Can", 20m, actor);
        var original = product.ApplyMovement(StockMovementType.Purchase, 10m, actor, "intake", null, 8m);
        var first = product.ApplyMovement(StockMovementType.IntakeCorrection, 2m, actor, "correction one", null, null, "StockMovement", original.Id);
        var second = product.ApplyMovement(StockMovementType.IntakeCorrection, 3m, actor, "correction two", null, null, "StockMovement", original.Id);
        // Keep the original on the one-row page, while its linked corrections are older.
        typeof(StockMovement).GetProperty(nameof(StockMovement.CreatedAt))!.SetValue(original, DateTimeOffset.UtcNow.AddMinutes(1));
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var handler = new InventoryHandler(new ProductRepository(db), new Uow(), new Audit(), StockGates.Open);
        var row = Assert.Single(await handler.GetMovementsAsync(product.Id, 1));
        Assert.Equal(original.Id, row.Id);
        Assert.Equal(5m, row.CorrectedQuantity);
        Assert.Equal(10m, row.QtyDelta);
        Assert.Equal(5m, row.ForCaller(false).CorrectedQuantity);
        Assert.Equal(0m, row.ForCaller(false).UnitCost);
        Assert.Equal(-2m, first.QtyDelta);
        Assert.Equal(-3m, second.QtyDelta);
    }
}

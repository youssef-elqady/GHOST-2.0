using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>
/// The POS list (owner, 3 Dec 2026): a product waiting for its price is shown as a greyed card, not hidden, so the owner
/// sees the whole menu he just loaded. It still cannot be sold: the price rule is enforced at checkout, not by hiding.
/// </summary>
public sealed class PosProductListTests
{
    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }
    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private static async Task<InventoryHandler> Handler(GHOSTDbContext db)
    {
        var admin = Guid.NewGuid();
        db.Products.Add(Product.CreateActive("كولا", null, null, "مشروبات", "كانز", 20m, admin));
        db.Products.Add(Product.CreatePendingPricing("آيس كوفي", null, "مشروبات", "كوب", admin));
        var disabled = Product.CreateActive("قديم", null, null, "مشروبات", "كوب", 10m, admin);
        disabled.Disable();
        db.Products.Add(disabled);
        await db.SaveChangesAsync();
        return new InventoryHandler(new ProductRepository(db), new Uow(), new Audit(), StockGates.Open);
    }

    private static GHOSTDbContext Db() => new(new DbContextOptionsBuilder<GHOSTDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    [Fact]
    public async Task The_pos_list_shows_a_pending_pricing_product_next_to_the_active_ones()
    {
        await using var db = Db();
        var handler = await Handler(db);

        var list = await handler.ListAsync(GHOST.Domain.Enums.ProductStatus.Active, null, default, includePendingPricing: true);

        Assert.Contains(list, p => p.Name == "كولا");
        Assert.Contains(list, p => p.Name == "آيس كوفي" && p.Status == "PendingPricing");
        // A disabled product never reaches the POS, whatever the flag says.
        Assert.DoesNotContain(list, p => p.Name == "قديم");
    }

    [Fact]
    public async Task Without_the_flag_only_active_products_are_returned()
    {
        await using var db = Db();
        var handler = await Handler(db);

        var list = await handler.ListAsync(GHOST.Domain.Enums.ProductStatus.Active, null, default);

        Assert.Single(list);
        Assert.Equal("كولا", list[0].Name);
    }
}

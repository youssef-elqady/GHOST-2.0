using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Ingredients are their own module (owner, 3 Dec 23:57: "وفصلها"): the products list and the POS show sellable products
/// only, and an ingredient never shows up there. The intake screen asks for them explicitly, because stock arrives as
/// ingredients too, and the ingredients page keeps them all.
/// </summary>
public sealed class IngredientProductSeparationTests
{
    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }
    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private static GHOSTDbContext Db() => new(new DbContextOptionsBuilder<GHOSTDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<InventoryHandler> Handler(GHOSTDbContext db)
    {
        var admin = Guid.NewGuid();
        db.Products.Add(Product.CreateActive("كولا", null, null, "مشروبات", "كانز", 20m, admin));
        db.Products.Add(Product.CreateIngredient("سكر", "جم", admin, GHOST.Domain.Enums.IngredientUnitKind.Weight));
        db.Products.Add(Product.CreateIngredient("لبن", "مل", admin, GHOST.Domain.Enums.IngredientUnitKind.Volume));
        await db.SaveChangesAsync();
        return new InventoryHandler(new ProductRepository(db), new Uow(), new Audit(), StockGates.Open);
    }

    [Fact]
    public async Task The_products_list_has_no_ingredient_in_it()
    {
        await using var db = Db();
        var handler = await Handler(db);

        var rows = await handler.ListAsync(null, null);

        Assert.Equal(new[] { "كولا" }, rows.Select(r => r.Name).ToArray());
        Assert.DoesNotContain(rows, r => r.Name == "سكر" || r.Name == "لبن");
    }

    [Fact]
    public async Task The_pos_list_has_no_ingredient_in_it()
    {
        await using var db = Db();
        var handler = await Handler(db);

        var rows = await handler.ListAsync(GHOST.Domain.Enums.ProductStatus.Active, null, includePendingPricing: true);

        Assert.Equal(new[] { "كولا" }, rows.Select(r => r.Name).ToArray());
    }

    [Fact]
    public async Task The_intake_screen_still_sees_the_ingredients_it_receives()
    {
        await using var db = Db();
        var handler = await Handler(db);

        var rows = await handler.ListAsync(null, null, includeIngredients: true);

        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => r.Name == "سكر");
        Assert.Contains(rows, r => r.Name == "لبن");
    }

    [Fact]
    public async Task Search_does_not_drag_an_ingredient_into_the_products_list()
    {
        await using var db = Db();
        var handler = await Handler(db);

        var rows = await handler.ListAsync(null, "سكر");

        Assert.Empty(rows);
    }
}

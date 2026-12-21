using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>
/// The owner, 6 Dec 2026: the ready products (a can, a bottle) track stock and each sale deducts one unit of the sold
/// product, never twice; the venue enters the opening balances itself. A made drink must never gain an own stock row,
/// because its ingredients are what leave the shelf. The toggle is admin-only, audited, and reversible.
/// </summary>
public sealed class TrackStockTests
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

    private static GHOSTDbContext Db() => new(new DbContextOptionsBuilder<GHOSTDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<(InventoryHandler Handler, Product Ready, Product Drink, Product Sugar, Audit Audit)> Seed(GHOSTDbContext db)
    {
        var admin = Guid.NewGuid();
        // Seeded the way the venue seed has them today: the ready products and the made drinks both untracked.
        var ready = Product.CreateActive("بيبسي", null, null, "مشروبات غازية", "كانز", 25m, admin, trackStock: false);
        var drink = Product.CreateActive("موهيتو", null, null, "موهيتو", "كوب", 60m, admin, trackStock: false);
        var sugar = Product.CreateIngredient("سكر أبيض", "جرام", admin, GHOST.Domain.Enums.IngredientUnitKind.Weight);
        db.Products.AddRange(ready, drink, sugar);
        db.RecipeLines.Add(RecipeLine.Create(drink.Id, sugar.Id, 5m));
        await db.SaveChangesAsync();
        var audit = new Audit();
        var handler = new InventoryHandler(new ProductRepository(db), new Uow(), audit, StockGates.Open, catalog: new CatalogStore(db));
        return (handler, ready, drink, sugar, audit);
    }

    [Fact]
    public async Task A_ready_product_starts_tracking_and_each_sale_would_deduct_its_own_row()
    {
        await using var db = Db();
        var (handler, ready, _, _, audit) = await Seed(db);

        var result = await handler.SetTrackStockAsync(ready.Id, true, Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.True(result.Value!.TrackStock);
        Assert.Equal(new[] { "Product.TrackStockEnabled" }, audit.Actions);
    }

    [Fact]
    public async Task Asking_for_the_same_state_twice_writes_no_second_audit_entry()
    {
        await using var db = Db();
        var (handler, ready, _, _, audit) = await Seed(db);
        var actor = Guid.NewGuid();

        Assert.True((await handler.SetTrackStockAsync(ready.Id, true, actor)).IsSuccess);
        Assert.True((await handler.SetTrackStockAsync(ready.Id, true, actor)).IsSuccess);

        Assert.Equal(new[] { "Product.TrackStockEnabled" }, audit.Actions);
    }

    [Fact]
    public async Task A_made_drink_is_refused_an_own_stock_row()
    {
        await using var db = Db();
        var (handler, _, drink, _, audit) = await Seed(db);

        var result = await handler.SetTrackStockAsync(drink.Id, true, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Contains("no stock row of its own", result.Error);
        Assert.False(drink.TrackStock);
        Assert.Empty(audit.Actions);
    }

    [Fact]
    public async Task An_ingredient_never_stops_tracking()
    {
        await using var db = Db();
        var (handler, _, _, sugar, _) = await Seed(db);

        var result = await handler.SetTrackStockAsync(sugar.Id, false, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.True(sugar.TrackStock);
    }

    [Fact]
    public async Task Tracking_can_be_switched_back_off()
    {
        await using var db = Db();
        var (handler, ready, _, _, audit) = await Seed(db);
        var actor = Guid.NewGuid();

        Assert.True((await handler.SetTrackStockAsync(ready.Id, true, actor)).IsSuccess);
        var off = await handler.SetTrackStockAsync(ready.Id, false, actor);

        Assert.True(off.IsSuccess, off.Error);
        Assert.False(off.Value!.TrackStock);
        Assert.Equal(new[] { "Product.TrackStockEnabled", "Product.TrackStockDisabled" }, audit.Actions);
    }
    // Owner (7 Dec 2026): a product a drink's recipe pours never stops tracking. The rule sits in the entity, so a caller
    // other than the inventory handler cannot switch it off behind the sale that keeps deducting from it.
    [Fact]
    public void The_domain_refuses_to_stop_tracking_a_product_an_approved_recipe_pours()
    {
        var admin = Guid.NewGuid();
        var ready = Product.CreateActive("بيبسي", null, null, "مشروبات غازية", "كانز", 25m, admin, trackStock: true);

        var refused = Assert.Throws<BusinessRuleValidationException>(() => ready.StopTracking(true));

        Assert.Contains("used in a drink's recipe", refused.Message);
        Assert.True(ready.TrackStock);
        ready.StopTracking(false);
        Assert.False(ready.TrackStock);
    }

    [Fact]
    public async Task A_product_an_approved_recipe_pours_never_stops_tracking()
    {
        await using var db = Db();
        var (handler, ready, drink, _, audit) = await Seed(db);
        db.RecipeLines.Add(RecipeLine.Create(drink.Id, ready.Id, 1m));
        await db.SaveChangesAsync();
        drink.MarkRecipeDraft();
        drink.ApproveRecipe(Guid.NewGuid());
        await db.SaveChangesAsync();
        var actor = Guid.NewGuid();
        Assert.True((await handler.SetTrackStockAsync(ready.Id, true, actor)).IsSuccess);

        var off = await handler.SetTrackStockAsync(ready.Id, false, actor);

        Assert.False(off.IsSuccess);
        Assert.Contains("used in a drink's recipe", off.Error);
        Assert.Equal(new[] { "Product.TrackStockEnabled" }, audit.Actions);
        Assert.True((await handler.SetTrackStockAsync(ready.Id, true, actor)).IsSuccess);
    }

    [Fact]
    public async Task A_product_only_a_draft_recipe_pours_can_stop_tracking()
    {
        // A draft deducts nothing until the venue approves it, so it cannot be what keeps a product tracking for ever.
        await using var db = Db();
        var (handler, ready, drink, _, _) = await Seed(db);
        db.RecipeLines.Add(RecipeLine.Create(drink.Id, ready.Id, 1m));
        drink.MarkRecipeDraft();
        await db.SaveChangesAsync();
        var actor = Guid.NewGuid();
        Assert.True((await handler.SetTrackStockAsync(ready.Id, true, actor)).IsSuccess);

        var off = await handler.SetTrackStockAsync(ready.Id, false, actor);

        Assert.True(off.IsSuccess, off.Error);
        Assert.False(off.Value!.TrackStock);
    }

}

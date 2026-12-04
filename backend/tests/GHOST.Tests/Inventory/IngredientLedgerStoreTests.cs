using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>The ledger read against a real EF model: it reads the append-only rows and never writes one.</summary>
public sealed class IngredientLedgerStoreTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static GHOSTDbContext NewDb() => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<Product> MilkWithTwoMovementsAsync(GHOSTDbContext db)
    {
        var milk = Product.CreateIngredient("لبن", "", Admin, IngredientUnitKind.Volume);
        milk.DefineIngredientUnit(IngredientUnitKind.Volume, "كرتونة", 1000m);
        milk.ApplyMovement(StockMovementType.Purchase, 5000m, Admin, "Stock receipt", unitCost: 0.03m);
        milk.ConsumeForRecipe(250m, Admin, "Sale 2026-0001", null, nameof(Sale), Guid.NewGuid());
        db.Products.Add(milk);
        await db.SaveChangesAsync();
        return milk;
    }

    [Fact]
    public async Task The_ledger_lists_every_movement_with_its_stored_balance()
    {
        await using var db = NewDb();
        var milk = await MilkWithTwoMovementsAsync(db);

        var source = await new IngredientLedgerStore(db).ReadAsync(milk.Id, null, null);

        Assert.NotNull(source);
        Assert.Equal(2, source!.Rows.Count);
        Assert.Equal(new[] { 4750m, 5000m }, source.Rows.Select(r => r.BalanceAfter).OrderByDescending(b => b).ToArray());
        Assert.Equal(4750m, source.CurrentStock);
        Assert.Equal(0m, source.OpeningBalance);
        Assert.Equal("كرتونة", source.PackName);
    }

    [Fact]
    public async Task A_range_after_the_movements_opens_at_the_balance_they_left()
    {
        await using var db = NewDb();
        var milk = await MilkWithTwoMovementsAsync(db);

        var source = await new IngredientLedgerStore(db).ReadAsync(milk.Id, DateTimeOffset.UtcNow.AddDays(1), null);

        Assert.Empty(source!.Rows);
        Assert.Equal(4750m, source.OpeningBalance);
    }

    [Fact]
    public async Task A_product_that_is_not_an_ingredient_has_no_ledger_here()
    {
        await using var db = NewDb();
        var drink = Product.CreateIngredient("x", "", Admin, IngredientUnitKind.Piece);
        await MilkWithTwoMovementsAsync(db);

        Assert.Null(await new IngredientLedgerStore(db).ReadAsync(Guid.NewGuid(), null, null));
        Assert.NotNull(drink);
    }

    [Fact]
    public async Task Reading_the_ledger_leaves_the_history_untouched()
    {
        await using var db = NewDb();
        var milk = await MilkWithTwoMovementsAsync(db);
        var before = await db.StockMovements.CountAsync();

        _ = await new IngredientLedgerStore(db).ReadAsync(milk.Id, null, null);

        Assert.Equal(before, await db.StockMovements.CountAsync());
        Assert.False(db.ChangeTracker.HasChanges());
    }
}

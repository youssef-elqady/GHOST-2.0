using GHOST.Application.Common.Result;
using GHOST.Application.Consumption;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The owner's question (4 Dec 2026) on a real SQL Server: does a drink take its raw materials out of stock exactly once,
/// even when two tills sell it at the same instant, and does a refused sale leave the stock untouched.
/// Every test seeds its own rows in a throwaway GHOST_IT_* database and never touches anything else.
/// </summary>
public sealed class DrinkDeductionSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static async Task<Guid> SeedIngredientAsync(Guid createdBy, string name, decimal stock, decimal unitCost)
    {
        await using var db = ScratchDb.NewContext();
        var ingredient = Product.CreateIngredient(name + "_" + Guid.NewGuid().ToString("N")[..8], "g", createdBy);
        ingredient.ApplyMovement(StockMovementType.Purchase, stock, createdBy, "scratch seed", unitCost: unitCost);
        db.Products.Add(ingredient);
        await db.SaveChangesAsync();
        return ingredient.Id;
    }

    private static async Task<Guid> SeedSellableAsync(Guid createdBy, decimal price, decimal stock)
    {
        await using var db = ScratchDb.NewContext();
        var product = Product.CreateActive("P_" + Guid.NewGuid().ToString("N")[..8], null, null, "Test", "pcs", price, createdBy);
        if (stock > 0)
            product.ApplyMovement(StockMovementType.Purchase, stock, createdBy, "scratch seed", unitCost: price / 2);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    private static async Task<Guid> SeedDrinkAsync(Guid createdBy, decimal price, params (Guid IngredientId, decimal Quantity)[] lines)
    {
        await using var db = ScratchDb.NewContext();
        var drink = Product.CreateActive("D_" + Guid.NewGuid().ToString("N")[..8], null, null, "Test", "cup", price, createdBy, trackStock: false);
        db.Products.Add(drink);
        await db.SaveChangesAsync();
        foreach (var (ingredientId, quantity) in lines)
            db.RecipeLines.Add(RecipeLine.Create(drink.Id, ingredientId, quantity));
        await db.SaveChangesAsync();
        return drink.Id;
    }

    private static SaleHandler NewHandler(GHOSTDbContext db)
        => new(new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
            new UnitOfWork(db), new AuditTrail(db), writeTransaction: new SqlWriteTransaction(db), catalog: new CatalogStore(db));

    private static StaffConsumptionHandler NewConsumptionHandler(GHOSTDbContext db)
        => new(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            new AuditTrail(db), new SqlWriteTransaction(db), new CatalogStore(db));

    [ScratchFact]
    public async Task Two_sales_of_the_same_drink_at_the_same_instant_deduct_the_ingredient_twice_not_once()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var beans = await SeedIngredientAsync(admin, "beans", 1000m, 0.5m);
        var drink = await SeedDrinkAsync(admin, 30m, (beans, 18m));

        async Task<Result<SaleDto>> SellOnce(string key)
        {
            await using var db = ScratchDb.NewContext();
            return await NewHandler(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(drink, 1m) }, null, null, key));
        }

        var results = await Task.WhenAll(SellOnce("dd-a-" + Guid.NewGuid()), SellOnce("dd-b-" + Guid.NewGuid()));

        Assert.True(results[0].IsSuccess, results[0].Error);
        Assert.True(results[1].IsSuccess, results[1].Error);
        await using var check = ScratchDb.NewContext();
        // Two cups, 18 g each: 1000 - 36 = 964. A lost update would leave 982.
        Assert.Equal(964m, await check.Products.Where(p => p.Id == beans).Select(p => p.StockQuantity).SingleAsync());
        Assert.Equal(2, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
        var consumptions = await check.StockMovements
            .Where(m => m.ProductId == beans && m.Type == StockMovementType.RecipeConsumption).ToListAsync();
        Assert.Equal(2, consumptions.Count);
        Assert.Equal(-36m, consumptions.Sum(m => m.QtyDelta));
    }

    [ScratchFact]
    public async Task A_sale_and_a_staff_take_of_the_same_drink_at_the_same_instant_both_deduct()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var beans = await SeedIngredientAsync(admin, "beans", 1000m, 0.5m);
        var drink = await SeedDrinkAsync(admin, 30m, (beans, 18m));

        async Task<Result<SaleDto>> Sell()
        {
            await using var db = ScratchDb.NewContext();
            return await NewHandler(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(drink, 1m) }, null, null, "dd-s-" + Guid.NewGuid()));
        }

        async Task<Result<ConsumptionSnapshot>> Take()
        {
            await using var db = ScratchDb.NewContext();
            return await NewConsumptionHandler(db).RecordAsync(new RecordConsumptionCommand(
                staff, staff, drink, 1m, null, null, "dd-c-" + Guid.NewGuid()));
        }

        var sale = await Sell();
        var take = await Take();
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.True(take.IsSuccess, take.Error);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(964m, await check.Products.Where(p => p.Id == beans).Select(p => p.StockQuantity).SingleAsync());
        var rows = await check.StockMovements
            .Where(m => m.ProductId == beans && m.Type == StockMovementType.RecipeConsumption).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(-36m, rows.Sum(m => m.QtyDelta));
    }

    [ScratchFact]
    public async Task A_refused_drink_sale_leaves_the_ingredient_stock_exactly_as_it_was()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var beans = await SeedIngredientAsync(admin, "beans", 1000m, 0.5m);
        var can = await SeedSellableAsync(admin, 15m, stock: 0m);   // the shelf is empty, so the drink cannot be poured
        var drink = await SeedDrinkAsync(admin, 45m, (beans, 18m), (can, 1m));

        await using var db = ScratchDb.NewContext();
        var result = await NewHandler(db).CheckoutCashAsync(new CheckoutCommand(
            shiftId, staff, false, new[] { new SaleLineInput(drink, 1m) }, null, null, "dd-refused-" + Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        await using var check = ScratchDb.NewContext();
        // The whole checkout is one transaction: the beans that were already taken out went back.
        Assert.Equal(1000m, await check.Products.Where(p => p.Id == beans).Select(p => p.StockQuantity).SingleAsync());
        Assert.Equal(0, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
        Assert.Equal(0, await check.StockMovements.CountAsync(m => m.ProductId == beans && m.Type == StockMovementType.RecipeConsumption));
    }
}

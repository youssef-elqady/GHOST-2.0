using GHOST.Application.Catalog;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Item 5 of the ordered production fixes: protect the inventory and the recipes, and prove a drink is never deducted
/// twice - executed against a real SQL Server, not in memory.
///
/// DEF-5 of the defect register (19 Dec 2026): a component of an approved recipe whose own stock row is not tracked.
/// The sale deducted from that row, the stock constraint refused the negative balance, and the whole drink became
/// unsellable with a bare database error. The first three tests take the three entry points in order - the recipe line,
/// the approval, and a recipe that is already approved in the database - and the fourth takes the healthy case, so the
/// fix is proven to refuse the broken recipe without refusing a good one.
///
/// The owner's release condition of 7 Dec 2026 (a product is never deducted twice for the same thing) is proven here on
/// the real stack: the unit suite proves the guards with in-memory fakes, and the register is explicit that an in-memory
/// pass is not evidence for SQL Server. Every test reads the balance and the movement rows back and prints the opening
/// stock, what the operation deducts and the closing balance.
/// </summary>
public sealed class RecipeStockIntegritySqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public RecipeStockIntegritySqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    public Task InitializeAsync() => ScratchDb.EnterAsync();

    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    // ---------- the production graphs, one DbContext per request ----------

    private static CatalogHandler CatalogFor(GHOSTDbContext db)
        => new(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), new AuditTrail(db));

    private static SaleHandler SaleFor(GHOSTDbContext db) => new(
        new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
        new UnitOfWork(db), new AuditTrail(db), StockGates.For(db),
        writeTransaction: new SqlWriteTransaction(db), catalog: new CatalogStore(db));

    // ---------- seeding ----------

    private static string Unique(string label) => label + " " + Guid.NewGuid().ToString("N")[..8];

    /// <summary>A drink made on site: its own row is not a balance, so it does not track stock.</summary>
    private static async Task<(Guid Id, string Name)> SeedMadeDrinkAsync(Guid admin, string label, decimal price = 50m)
    {
        await using var db = ScratchDb.NewContext();
        var name = Unique(label);
        var drink = Product.CreateActive(name, null, null, "مشروبات", "كوب", price, admin, trackStock: false);
        db.Products.Add(drink);
        await db.SaveChangesAsync();
        return (drink.Id, name);
    }

    /// <summary>A bulk material: always tracked, and allowed to go below zero (sell and flag).</summary>
    private static async Task<(Guid Id, string Name)> SeedIngredientAsync(Guid admin, string label, decimal stock, decimal unitCost)
    {
        await using var db = ScratchDb.NewContext();
        var name = Unique(label);
        var ingredient = Product.CreateIngredient(name, "جم", admin);
        ingredient.ApplyMovement(StockMovementType.Purchase, stock, admin, "CI opening stock", unitCost: unitCost);
        db.Products.Add(ingredient);
        await db.SaveChangesAsync();
        return (ingredient.Id, name);
    }

    /// <summary>
    /// The shape DEF-5 describes: a sellable product the shop never counted, with no recipe of its own, so the only row
    /// a sale can deduct is the one nobody tracks.
    /// </summary>
    private static async Task<(Guid Id, string Name)> SeedUntrackedItemAsync(Guid admin, string label)
    {
        await using var db = ScratchDb.NewContext();
        var name = Unique(label);
        var item = Product.CreateActive(name, null, null, "مشروبات", "علبة", 30m, admin, trackStock: false);
        db.Products.Add(item);
        await db.SaveChangesAsync();
        return (item.Id, name);
    }

    /// <summary>A recipe row written straight into the table, the way a database that predates the guard already has it.</summary>
    private static async Task SeedRecipeRowsAsync(Guid drinkId, Guid approvedBy, bool approve, params (Guid Id, decimal Quantity)[] lines)
    {
        await using var db = ScratchDb.NewContext();
        foreach (var (ingredientId, quantity) in lines)
            db.RecipeLines.Add(RecipeLine.Create(drinkId, ingredientId, quantity));
        var drink = await db.Products.SingleAsync(p => p.Id == drinkId);
        // The state the recipe screen would have left: writing a line makes a draft (RecipeLine written straight into
        // the table skips that, so the seed states it), and an approved recipe is one that went through the approval.
        drink.MarkRecipeDraft();
        if (approve)
            drink.ApproveRecipe(approvedBy);
        await db.SaveChangesAsync();
    }

    // ---------- reading the result back ----------

    private static async Task<decimal> StockAsync(Guid productId)
    {
        await using var db = ScratchDb.NewContext();
        return (await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId)).StockQuantity;
    }

    private static async Task<List<StockMovement>> MovementsAsync(Guid productId, StockMovementType type)
    {
        await using var db = ScratchDb.NewContext();
        return await db.StockMovements.AsNoTracking()
            .Where(m => m.ProductId == productId && m.Type == type)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync();
    }

    private static string Key(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N");

    // ---------- DEF-5: the three entry points ----------

    /// <summary>
    /// Entry point one, the recipe line. The Admin cannot even write the line that would break the sale, and the refusal
    /// names the item so it can be fixed.
    /// </summary>
    [ScratchFact]
    public async Task A_recipe_line_refuses_a_component_whose_stock_is_not_tracked()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var drink = await SeedMadeDrinkAsync(admin, "موكا");
        var loose = await SeedUntrackedItemAsync(admin, "صوص شوكولاتة");

        await using var db = ScratchDb.NewContext();
        var result = await CatalogFor(db).SetRecipeLineAsync(drink.Id, loose.Id, 20m, admin);
        _output.WriteLine("the line is refused with: " + result.Error);

        Assert.False(result.IsSuccess);
        Assert.Contains(loose.Name, result.Error!);
        Assert.Contains("track", result.Error!);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(0, await check.RecipeLines.CountAsync(l => l.ProductId == drink.Id));
        Assert.Equal(RecipeStatus.None, (await check.Products.AsNoTracking().SingleAsync(p => p.Id == drink.Id)).RecipeStatus);
    }

    /// <summary>
    /// Entry point two, the approval. A draft that already carries such a line - written before this guard existed -
    /// cannot become an approved recipe, so it never starts deducting, and the drink stays a draft.
    /// </summary>
    [ScratchFact]
    public async Task Approving_a_recipe_that_pours_an_untracked_item_is_refused_and_the_recipe_stays_draft()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var drink = await SeedMadeDrinkAsync(admin, "لاتيه");
        var loose = await SeedUntrackedItemAsync(admin, "صوص كراميل");
        await SeedRecipeRowsAsync(drink.Id, admin, false, (loose.Id, 1m));

        await using (var db = ScratchDb.NewContext())
            Assert.Equal(RecipeStatus.Draft, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == drink.Id)).RecipeStatus);

        await using (var db = ScratchDb.NewContext())
        {
            var result = await CatalogFor(db).ApproveRecipeAsync(drink.Id, admin);
            _output.WriteLine("the approval is refused with: " + result.Error);
            Assert.False(result.IsSuccess);
            Assert.Contains(loose.Name, result.Error!);
            Assert.Contains("track", result.Error!);
        }

        await using var check = ScratchDb.NewContext();
        Assert.Equal(RecipeStatus.Draft, (await check.Products.AsNoTracking().SingleAsync(p => p.Id == drink.Id)).RecipeStatus);
    }

    /// <summary>
    /// Entry point three, the till, for a recipe that is already approved in the database. Before the fix the sale threw
    /// the stock constraint's error (a bare 500 for the cashier); now it is refused by name, and it takes nothing: the
    /// ingredient keeps its balance, no movement is written and no invoice exists.
    /// </summary>
    [ScratchFact]
    public async Task Selling_a_drink_whose_recipe_pours_an_untracked_item_is_refused_by_name_and_takes_nothing()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var milk = await SeedIngredientAsync(admin, "لبن", 1000m, 0.02m);
        var loose = await SeedUntrackedItemAsync(admin, "صوص بندق");
        var drink = await SeedMadeDrinkAsync(admin, "كابتشينو");
        await SeedRecipeRowsAsync(drink.Id, admin, true, (milk.Id, 200m), (loose.Id, 1m));

        string outcome;
        string? error = null;
        var succeeded = false;
        try
        {
            await using var db = ScratchDb.NewContext();
            var sale = await SaleFor(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(drink.Id, 1m) }, null, null, Key("recipe-untracked")));
            succeeded = sale.IsSuccess;
            error = sale.Error;
            outcome = sale.IsSuccess ? "sold" : "refused: " + sale.Error;
        }
        catch (Exception exception)
        {
            outcome = "threw: " + exception.GetType().Name + ": " + exception.Message;
        }

        _output.WriteLine("selling the drink: " + outcome);
        _output.WriteLine($"opening milk 1000.000 -> closing {await StockAsync(milk.Id):N3}");

        Assert.False(succeeded);
        Assert.NotNull(error);
        Assert.Contains(loose.Name, error!);
        Assert.Contains("track", error!);
        Assert.Equal(1000m, await StockAsync(milk.Id));
        Assert.Empty(await MovementsAsync(milk.Id, StockMovementType.RecipeConsumption));
        await using var check = ScratchDb.NewContext();
        Assert.Equal(0, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
    }

    // ---------- the healthy case, with the numbers ----------

    /// <summary>
    /// A valid recipe sells normally and takes each component once, in one movement per component. This is the control:
    /// the guard above must refuse the broken recipe without refusing this one.
    /// </summary>
    [ScratchFact]
    public async Task A_drink_with_a_valid_recipe_sells_and_takes_each_component_once()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var milk = await SeedIngredientAsync(admin, "لبن", 1000m, 0.02m);
        var sugar = await SeedIngredientAsync(admin, "سكر", 500m, 0.01m);
        var drink = await SeedMadeDrinkAsync(admin, "شيك لبن");

        await using (var db = ScratchDb.NewContext())
        {
            var catalog = CatalogFor(db);
            Assert.True((await catalog.SetRecipeLineAsync(drink.Id, milk.Id, 200m, admin)).IsSuccess);
            Assert.True((await catalog.SetRecipeLineAsync(drink.Id, sugar.Id, 20m, admin)).IsSuccess);
            var approved = await catalog.ApproveRecipeAsync(drink.Id, admin);
            Assert.True(approved.IsSuccess, approved.Error);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var sale = await SaleFor(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(drink.Id, 1m) }, null, null, Key("recipe-once")));
            Assert.True(sale.IsSuccess, sale.Error);
        }

        var milkClosing = await StockAsync(milk.Id);
        var sugarClosing = await StockAsync(sugar.Id);
        _output.WriteLine($"opening: milk 1000.000, sugar 500.000; one drink deducts 200.000 and 20.000; closing: milk {milkClosing:N3}, sugar {sugarClosing:N3}");

        Assert.Equal(800m, milkClosing);
        Assert.Equal(480m, sugarClosing);

        var pouredMilk = Assert.Single(await MovementsAsync(milk.Id, StockMovementType.RecipeConsumption));
        Assert.Equal(-200m, pouredMilk.QtyDelta);
        Assert.Equal(800m, pouredMilk.BalanceAfter);
        var pouredSugar = Assert.Single(await MovementsAsync(sugar.Id, StockMovementType.RecipeConsumption));
        Assert.Equal(-20m, pouredSugar.QtyDelta);

        // A made drink has no row of its own to move: the ingredients are the stock it took.
        await using var check = ScratchDb.NewContext();
        Assert.Equal(0, await check.StockMovements.CountAsync(m => m.ProductId == drink.Id));
    }

    // ---------- the release condition: never deducted twice ----------

    /// <summary>
    /// The same checkout sent twice with the same idempotency key - the retry after a timeout - returns the first invoice
    /// and deducts nothing more. Proven on SQL Server, where the key lock and the unique index are what hold.
    /// </summary>
    [ScratchFact]
    public async Task A_retry_with_the_same_key_returns_the_invoice_and_deducts_nothing_more()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var milk = await SeedIngredientAsync(admin, "لبن", 1000m, 0.02m);
        var drink = await SeedMadeDrinkAsync(admin, "لاتيه بارد");
        await SeedRecipeRowsAsync(drink.Id, admin, true, (milk.Id, 200m));

        var key = Key("recipe-retry");
        SaleDto first;
        SaleDto second;
        await using (var db = ScratchDb.NewContext())
        {
            var sale = await SaleFor(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(drink.Id, 1m) }, null, null, key));
            Assert.True(sale.IsSuccess, sale.Error);
            first = sale.Value!;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var retry = await SaleFor(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(drink.Id, 1m) }, null, null, key));
            Assert.True(retry.IsSuccess, retry.Error);
            second = retry.Value!;
        }

        var closing = await StockAsync(milk.Id);
        _output.WriteLine($"opening milk 1000.000; the same key sent twice deducts 200.000 once; closing {closing:N3}; invoices: {first.InvoiceNumber} and {second.InvoiceNumber}");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(800m, closing);
        Assert.Single(await MovementsAsync(milk.Id, StockMovementType.RecipeConsumption));
        await using var check = ScratchDb.NewContext();
        Assert.Equal(1, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
    }

    /// <summary>
    /// A mixed cup that reaches one ingredient by two paths - through the juice and directly - takes it once, for the
    /// sum, in one movement. The diamond recipe from the owner's own menu shape.
    /// </summary>
    [ScratchFact]
    public async Task A_shared_component_reached_by_two_paths_is_taken_once_for_the_sum()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var mango = await SeedIngredientAsync(admin, "مانجو", 1000m, 0.2m);
        var juice = await SeedMadeDrinkAsync(admin, "عصير مانجو", 40m);
        var mix = await SeedMadeDrinkAsync(admin, "ميكس", 55m);

        await using (var db = ScratchDb.NewContext())
        {
            var catalog = CatalogFor(db);
            Assert.True((await catalog.SetRecipeLineAsync(juice.Id, mango.Id, 100m, admin)).IsSuccess);
            Assert.True((await catalog.ApproveRecipeAsync(juice.Id, admin)).IsSuccess);
            // Half a juice (which itself holds 100 g of mango) plus 50 g of mango named directly by the cup.
            Assert.True((await catalog.SetRecipeLineAsync(mix.Id, juice.Id, 0.5m, admin)).IsSuccess);
            Assert.True((await catalog.SetRecipeLineAsync(mix.Id, mango.Id, 50m, admin)).IsSuccess);
            var approved = await catalog.ApproveRecipeAsync(mix.Id, admin);
            Assert.True(approved.IsSuccess, approved.Error);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var sale = await SaleFor(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(mix.Id, 1m) }, null, null, Key("recipe-diamond")));
            Assert.True(sale.IsSuccess, sale.Error);
        }

        var closing = await StockAsync(mango.Id);
        _output.WriteLine($"opening mango 1000.000; one mixed cup deducts 50 + 50 = 100.000 in one movement; closing {closing:N3}");

        Assert.Equal(900m, closing);
        var poured = Assert.Single(await MovementsAsync(mango.Id, StockMovementType.RecipeConsumption));
        Assert.Equal(-100m, poured.QtyDelta);
    }

    /// <summary>
    /// One invoice that names the same drink twice is refused whole, so no shape exists in which one invoice deducts a
    /// drink twice - and the refusal leaves the balance untouched.
    /// </summary>
    [ScratchFact]
    public async Task One_invoice_naming_the_same_drink_twice_is_refused_and_takes_nothing()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var milk = await SeedIngredientAsync(admin, "لبن", 1000m, 0.02m);
        var drink = await SeedMadeDrinkAsync(admin, "كابتشينو مزدوج");
        await SeedRecipeRowsAsync(drink.Id, admin, true, (milk.Id, 200m));

        await using var db = ScratchDb.NewContext();
        var sale = await SaleFor(db).CheckoutCashAsync(new CheckoutCommand(
            shiftId, staff, false,
            new[] { new SaleLineInput(drink.Id, 1m), new SaleLineInput(drink.Id, 1m) }, null, null, Key("recipe-twice")));
        _output.WriteLine("two lines of one drink: " + (sale.IsSuccess ? "sold" : "refused: " + sale.Error));

        Assert.False(sale.IsSuccess);
        Assert.Equal(1000m, await StockAsync(milk.Id));
        Assert.Empty(await MovementsAsync(milk.Id, StockMovementType.RecipeConsumption));
    }
}

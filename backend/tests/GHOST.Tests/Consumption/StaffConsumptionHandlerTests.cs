using GHOST.Application.Consumption;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Consumption;

/// <summary>Staff consumption on a real (in-memory) database: stock drops when staff take something and comes back when the Admin reverses it.</summary>
public sealed class StaffConsumptionHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static (GHOSTDbContext db, StaffConsumptionHandler handler) Build(Product product)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        db.Products.Add(product);
        db.SaveChanges();
        return (db, new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open));
    }

    private static Product Stocked(decimal price, decimal qty)
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", price, Admin);
        p.ApplyMovement(StockMovementType.Purchase, qty, Admin, "رصيد", unitCost: 5m);
        return p;
    }

    [Fact]
    public async Task Reversal_PutsTheStockBack()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 2m, null, null));
        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(8m, taken.Value!.StockAfter);

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value.Id, "خطأ"));
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(10m, reversed.Value!.StockAfter);
        Assert.Equal(10m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task ProductWithNoPrice_CannotBeChargedToStaff()
    {
        var cola = Stocked(20m, 10m);
        var unpriced = Product.CreatePendingPricing("منتج بلا سعر", null, "مشروبات", "علبة", Admin);
        var (db, handler) = Build(cola);
        await using var _ = db;
        db.Products.Add(unpriced);
        db.SaveChanges();

        var result = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, unpriced.Id, 1m, null, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("no price", result.Error);
        Assert.Empty(db.StaffConsumptions);
    }

    [Fact]
    public async Task The_same_idempotency_key_records_the_drink_once()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;

        var first = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 1m, null, null, "tap-1"));
        var replay = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 1m, null, null, "tap-1"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(replay.IsSuccess, replay.Error);
        Assert.Equal(first.Value!.Id, replay.Value!.Id);
        Assert.Single(db.StaffConsumptions);
        Assert.Equal(9m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task Record_DropsStock()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;
        var r = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 3m, null, null));
        Assert.True(r.IsSuccess, r.Error);
        Assert.Equal(7m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task Reverse_Twice_IsRefused_AndStockStaysPut()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 3m, null, null));
        await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, null));
        var again = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, null));
        Assert.False(again.IsSuccess);
        Assert.Equal(10m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task Record_RefusesMoreThanStock_AndWritesNoRow()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;
        var r = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 11m, null, null));
        Assert.False(r.IsSuccess);
        Assert.Empty(db.StaffConsumptions);
        Assert.Equal(10m, db.Products.Single().StockQuantity);
    }

    private sealed class Recipes : GHOST.Application.Catalog.ICatalogStore
    {
        public List<RecipeLine> Lines = new();
        public Task<IReadOnlyList<RecipeLine>> GetRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(Lines.Where(l => productIds.Contains(l.ProductId) && l.IsActive).ToList());
        /// <summary>Products whose recipe is still a draft: the approved view leaves them out (owner, 6 Dec 2026).</summary>
        public HashSet<Guid> Drafts = new();
        public Task<IReadOnlyList<RecipeLine>> GetApprovedRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(Lines
                .Where(l => productIds.Contains(l.ProductId) && l.IsActive && !Drafts.Contains(l.ProductId)).ToList());
        public Task<IReadOnlyList<RecipeLine>> GetRecipeAsync(Guid productId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(Lines.Where(l => l.ProductId == productId && l.IsActive).ToList());
        public Task<IReadOnlyList<RecipeLine>> GetRecipeIncludingInactiveAsync(Guid productId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(Lines.Where(l => l.ProductId == productId).ToList());
        public Task<IReadOnlyList<ProductCategory>> ListCategoriesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProductCategory?> GetCategoryAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProductCategory?> FindCategoryByNormalizedNameAsync(string n, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddCategoryAsync(ProductCategory c, CancellationToken ct = default) => throw new NotSupportedException();
        public void RemoveCategory(ProductCategory c) => throw new NotSupportedException();
        public Task<IReadOnlyList<Product>> ProductsInCategoryAsync(string n, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddRecipeLineAsync(RecipeLine l, CancellationToken ct = default) => throw new NotSupportedException();
        public void RemoveRecipeLine(RecipeLine l) => throw new NotSupportedException();
    }

    private static (GHOSTDbContext db, StaffConsumptionHandler handler, Recipes recipes, Product beans, Product cup, Product drink) BuildRecipeWorld(decimal beansStock, bool drinkTracksStock = false)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        var beans = Product.CreateIngredient("Beans", "g", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, beansStock, Admin, "seed", unitCost: 0.5m);
        var cup = Product.CreateIngredient("Cup", "pcs", Admin);
        cup.ApplyMovement(StockMovementType.Purchase, 100, Admin, "seed", unitCost: 2m);
        var drink = Product.CreateActive("Iced coffee", null, null, "Cold", "cup", 40m, Admin, trackStock: drinkTracksStock);
        db.Products.AddRange(beans, cup, drink);
        db.SaveChanges();
        var recipes = new Recipes();
        recipes.Lines.Add(RecipeLine.Create(drink.Id, beans.Id, 10m));
        recipes.Lines.Add(RecipeLine.Create(drink.Id, cup.Id, 1m));
        var handler = new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open, catalog: recipes);
        return (db, handler, recipes, beans, cup, drink);
    }

    [Fact]
    public async Task RecipeDrink_TakenByStaff_UsesIngredients_AndKeepsTheIngredientCost()
    {
        var (db, handler, _, beans, cup, drink) = BuildRecipeWorld(1000m);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(980m, db.Products.Single(p => p.Id == beans.Id).StockQuantity);
        Assert.Equal(98m, db.Products.Single(p => p.Id == cup.Id).StockQuantity);
        // Cost per drink = 10 x 0.5 + 1 x 2 = 7. Two drinks = 14. Charged to the person at the sale price: 2 x 40 = 80.
        var row = db.StaffConsumptions.Single();
        Assert.Equal(7m, row.UnitCost);
        Assert.Equal(14m, row.Cost);
        Assert.Equal(80m, row.Amount);
    }

    [Fact]
    public async Task RecipeDrink_WhenAnIngredientRunsOut_StillRecords_AndStockGoesNegative()
    {
        var (db, handler, _, beans, _, drink) = BuildRecipeWorld(5m);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 1m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(-5m, db.Products.Single(p => p.Id == beans.Id).StockQuantity);
    }

    /// <summary>
    /// A made drink whose own row still says "track stock": the intake screen refuses made items, so that row can only be
    /// empty or wrong. Taking the drink must charge its ingredients and leave the drink's own row alone, exactly as a sale
    /// does (Sale.cs:310). Moving that row too refused the take, or double-counted the drink.
    /// </summary>
    [Fact]
    public async Task RecipeDrink_WhoseOwnRowTracksStock_IsChargedToItsIngredientsOnly()
    {
        var (db, handler, _, beans, cup, drink) = BuildRecipeWorld(1000m, drinkTracksStock: true);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(980m, db.Products.Single(p => p.Id == beans.Id).StockQuantity);
        Assert.Equal(98m, db.Products.Single(p => p.Id == cup.Id).StockQuantity);
        // The drink's own row never moves: it is not a stock balance.
        Assert.Equal(0m, db.Products.Single(p => p.Id == drink.Id).StockQuantity);
        Assert.DoesNotContain(db.Products.Single(p => p.Id == drink.Id).Movements, m => m.Type == StockMovementType.StaffConsumption);
    }

    /// <summary>
    /// A recipe that names a sellable can (a can of soda poured into a drink) is consumed by a customer sale, so a staff
    /// take of the same drink must consume it too. The loop used to skip every line that was not an ingredient, which
    /// left the can's row untouched and made the staff take cost less than the sale of the same drink.
    /// </summary>
    [Fact]
    public async Task RecipeDrink_WhoseRecipeNamesASellableCan_DeductsThatCan()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        var can = Product.CreateActive("Soda can", null, null, "Drinks", "can", 15m, Admin);
        can.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 6m);
        var drink = Product.CreateActive("Mojito", null, null, "Mojito", "cup", 45m, Admin, trackStock: false);
        db.Products.AddRange(can, drink);
        db.SaveChanges();
        var recipes = new Recipes();
        recipes.Lines.Add(RecipeLine.Create(drink.Id, can.Id, 1m));
        var handler = new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open, catalog: recipes);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        // Two drinks, one can each: 10 -> 8, and one consumption row of -2 says why.
        Assert.Equal(8m, db.Products.Single(p => p.Id == can.Id).StockQuantity);
        Assert.Contains(db.Products.Single(p => p.Id == can.Id).Movements, m => m.Type == StockMovementType.RecipeConsumption && m.QtyDelta == -2m);
    }

    /// <summary>
    /// A recipe line may name another drink, not only a raw ingredient. A sale walks the whole graph down to what really
    /// leaves the shelf, so a staff take has to walk it too: reading only the direct lines either refused the take or
    /// charged the shop nothing for the sub-drink, whose own average cost is zero because it was never bought.
    /// </summary>
    [Fact]
    public async Task RecipeDrink_WhoseRecipeNamesAnotherDrink_DeductsTheLeaves()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        var lime = Product.CreateIngredient("Lime", "g", Admin);
        lime.ApplyMovement(StockMovementType.Purchase, 500, Admin, "seed", unitCost: 0.1m);
        var mix = Product.CreateActive("Mix", null, null, "Cold", "cup", 30m, Admin);          // never purchased: its own row is 0
        var mojito = Product.CreateActive("Mojito", null, null, "Cold", "cup", 45m, Admin, trackStock: false);
        var cup = Product.CreateActive("Cup", null, null, "Cold", "cup", 60m, Admin, trackStock: false);
        db.Products.AddRange(lime, mix, mojito, cup);
        db.SaveChanges();
        var recipes = new Recipes();
        recipes.Lines.Add(RecipeLine.Create(mix.Id, lime.Id, 20m));
        recipes.Lines.Add(RecipeLine.Create(mojito.Id, lime.Id, 10m));
        recipes.Lines.Add(RecipeLine.Create(cup.Id, mojito.Id, 1m));
        recipes.Lines.Add(RecipeLine.Create(cup.Id, mix.Id, 1m));
        var handler = new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open, catalog: recipes);
        await using var _ = db;

        // Two cups, so the cost can only read as a line total: a per-unit cost would give 3, not 6.
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cup.Id, 2m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        // 30 g a cup (10 from the mojito plus 20 from the mix), 60 g for two, both reaching the lime.
        Assert.Equal(440m, db.Products.Single(p => p.Id == lime.Id).StockQuantity);
        // The sub-drink's own row is not a balance and never moves.
        Assert.Equal(0m, db.Products.Single(p => p.Id == mix.Id).StockQuantity);
        Assert.DoesNotContain(db.Products.Single(p => p.Id == mix.Id).Movements, m => m.Type == StockMovementType.StaffConsumption);
        // 60 g x 0.1 = 6 charged to the shop, not 0 and not 3.
        Assert.Equal(6m, db.StaffConsumptions.Single().Cost);
    }

    /// <summary>
    /// Rounding happens once, on the amount actually taken. The expansion rounds at the end of the walk, so a take of
    /// seven must consume exactly what the sale of seven consumes; expanding one serving and multiplying afterwards
    /// rounds twice and drifts by a thousandth per leaf, which is the same drink costing two different amounts.
    /// </summary>
    [Fact]
    public async Task RecipeDrink_TakeOfSeven_ConsumesTheSameLeavesAsASaleOfSeven()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        var lime = Product.CreateIngredient("Lime", "g", Admin);
        lime.ApplyMovement(StockMovementType.Purchase, 100, Admin, "seed", unitCost: 0.1m);
        var mix = Product.CreateActive("Mix", null, null, "Cold", "cup", 30m, Admin);
        var cup = Product.CreateActive("Cup", null, null, "Cold", "cup", 60m, Admin, trackStock: false);
        db.Products.AddRange(lime, mix, cup);
        db.SaveChanges();
        var recipes = new Recipes();
        recipes.Lines.Add(RecipeLine.Create(mix.Id, lime.Id, 0.333m));
        recipes.Lines.Add(RecipeLine.Create(cup.Id, mix.Id, 0.333m));
        var handler = new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open, catalog: recipes);
        await using var _ = db;

        // What a sale of seven consumes: one expansion, one rounding at the end of the walk.
        var asSale = await RecipeExpansion.ToIngredientsAsync(new Dictionary<Guid, decimal> { [cup.Id] = 7m }, recipes.GetRecipesAsync);
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cup.Id, 7m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(100m - asSale[lime.Id], db.Products.Single(p => p.Id == lime.Id).StockQuantity);
    }

    /// <summary>
    /// A sellable can named by a recipe may not go negative on a staff take: the shop cannot hand out what it does not
    /// have. Refused before anything is written, so no consumption row survives and the stock is untouched.
    /// </summary>
    [Fact]
    public async Task RecipeDrink_RefusesASellableCanTheShopDoesNotHave_AndWritesNoRow()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        var can = Product.CreateActive("Soda can", null, null, "Drinks", "can", 15m, Admin);
        can.ApplyMovement(StockMovementType.Purchase, 1, Admin, "seed", unitCost: 6m);
        var drink = Product.CreateActive("Mojito", null, null, "Mojito", "cup", 45m, Admin, trackStock: false);
        db.Products.AddRange(can, drink);
        db.SaveChanges();
        var recipes = new Recipes();
        recipes.Lines.Add(RecipeLine.Create(drink.Id, can.Id, 1m));
        var handler = new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open, catalog: recipes);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));

        Assert.False(taken.IsSuccess);
        Assert.Contains("Insufficient stock", taken.Error);
        Assert.Equal(1m, db.Products.Single(p => p.Id == can.Id).StockQuantity);
        Assert.Empty(db.StaffConsumptions);
    }

    [Fact]
    public async Task Reversal_PutsBackExactlyWhatTheEntryTook_EvenIfTheRecipeChangedSince()
    {
        var (db, handler, recipes, beans, cup, drink) = BuildRecipeWorld(1000m);
        await using var _ = db;
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));
        Assert.True(taken.IsSuccess, taken.Error);

        recipes.Lines.Clear();
        recipes.Lines.Add(RecipeLine.Create(drink.Id, beans.Id, 99m));

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, "خطأ"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(1000m, db.Products.Single(p => p.Id == beans.Id).StockQuantity);
        Assert.Equal(100m, db.Products.Single(p => p.Id == cup.Id).StockQuantity);
    }

    /// <summary>
    /// A made drink's own row is not a stock balance: the take charges its ingredients and leaves that row alone. The
    /// reversal put the quantity back on that row whenever the product tracked stock, so reversing one staff drink
    /// invented drinks' worth of stock that no purchase ever brought in.
    /// </summary>
    [Fact]
    public async Task Reversal_OfARecipeDrink_DoesNotPutStockBackOnTheDrinksOwnRow()
    {
        var (db, handler, _, beans, cup, drink) = BuildRecipeWorld(1000m, drinkTracksStock: true);
        await using var _ = db;
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));
        Assert.True(taken.IsSuccess, taken.Error);

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, "خطأ"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        // What the two drinks really used comes back.
        Assert.Equal(1000m, db.Products.Single(p => p.Id == beans.Id).StockQuantity);
        Assert.Equal(100m, db.Products.Single(p => p.Id == cup.Id).StockQuantity);
        // The drink's own row never moved on the take, so the reversal leaves it at zero.
        Assert.Equal(0m, db.Products.Single(p => p.Id == drink.Id).StockQuantity);
        Assert.DoesNotContain(db.Products.Single(p => p.Id == drink.Id).Movements,
            m => m.Type == StockMovementType.StaffConsumptionReversal);
    }

    /// <summary>
    /// Owner, 6 Dec 2026: a draft recipe deducts nothing until the venue approves it. The sale reads only approved
    /// recipes (SaleHandler.cs:371, pinned by SaleHandlerIdempotencyTests.A_draft_recipe_deducts_nothing_until_it_is_approved);
    /// the staff take read every recipe, so a draft deducted its ingredients on the staff path alone.
    /// </summary>
    [Fact]
    public async Task ADraftRecipeDeductsNothingWhenStaffTakeTheDrink()
    {
        var (db, handler, recipes, beans, cup, drink) = BuildRecipeWorld(1000m);
        await using var _ = db;
        recipes.Drafts.Add(drink.Id); // lines exist, nothing approved yet
        drink.MarkRecipeDraft();

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, drink.Id, 2m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(1000m, db.Products.Single(p => p.Id == beans.Id).StockQuantity);
        Assert.Equal(100m, db.Products.Single(p => p.Id == cup.Id).StockQuantity);
        Assert.DoesNotContain(db.Products.Single(p => p.Id == beans.Id).Movements,
            m => m.Type == StockMovementType.RecipeConsumption);
        // A draft costs the product's own average cost, exactly as a sale of the same drink does: zero here.
        Assert.Equal(0m, db.StaffConsumptions.Single().Cost);
    }
}

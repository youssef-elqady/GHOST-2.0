using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Application.Consumption;
using GHOST.Application.Inventory;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.V2;

/// <summary>
/// The owner's question (4 Dec 2026): does a drink really take its raw materials out of stock, and are the numbers right.
/// Every test here states the stock before, the deduction the recipe says, the stock after, and the cost the shop keeps.
/// These run on the EF in-memory provider: they prove the arithmetic and the wiring, not the SQL transaction.
/// </summary>
public sealed class DrinkDeductionAuditTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Sales : ISaleRepository
    {
        public List<Sale> Rows = new();
        public int Counter;

        public Task<Sale?> GetAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(s => s.Id == id));

        public Task<Sale?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(s => s.IdempotencyKey == key));

        public Task<bool> SessionIsInvoicedAsync(Guid sessionId, CancellationToken ct = default) => Task.FromResult(false);

        public Task<string> NextInvoiceNumberAsync(DateTimeOffset now, CancellationToken ct = default)
            => Task.FromResult($"GS-2026-{++Counter:D5}");

        public Task<IReadOnlyList<Sale>> ListAsync(Guid? shiftId, SaleStatus? status, Guid? createdById, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Sale>>(Rows);

        public Task AddAsync(Sale sale, CancellationToken ct = default)
        {
            Rows.Add(sale);
            return Task.CompletedTask;
        }
    }

    private sealed class Shifts : IShiftRepository
    {
        public Shift Shift = null!;

        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(Shift.Status == ShiftStatus.Open ? new List<Shift> { Shift } : new List<Shift>());

        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(new List<Shift>());

        public Task<Shift?> GetWithCashAsync(Guid shiftId, CancellationToken ct = default) => Task.FromResult<Shift?>(Shift);
        public Task<Shift?> GetAsync(Guid shiftId, CancellationToken ct = default) => Task.FromResult<Shift?>(Shift);
        public Task<bool> HandoverExistsAsync(Guid f, Guid t, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoSessions : ISessionRepository
    {
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Device?>(null);
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session session, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Audit : IAuditTrail
    {
        public List<string> Actions = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null)
            => Actions.Add(action);
    }

    /// <summary>One in-memory database with the real repositories, so stock, movements and rows are really saved.</summary>
    private sealed class World
    {
        public readonly GHOSTDbContext Db;
        public readonly Sales Sales = new();
        public readonly Shifts Shifts = new();
        public readonly Audit Audit = new();
        public readonly Shift Shift;
        public readonly SaleHandler Sale;
        public readonly StaffConsumptionHandler Consumption;
        public readonly StocktakeHandler Stocktakes;

        public World()
        {
            Db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
            Db.Users.Add(new ApplicationUser { Id = Staff, UserName = "staff_" + Guid.NewGuid().ToString("N")[..8], FullName = "موظف" });
            Db.SaveChanges();

            Shift = new BusinessDay(new DateOnly(2026, 12, 4)).OpenShift(Staff, 500m);
            Shifts.Shift = Shift;

            var products = new ProductRepository(Db);
            var unitOfWork = new UnitOfWork(Db);
            Sale = new SaleHandler(Sales, products, Shifts, new NoSessions(), unitOfWork, Audit,
                writeTransaction: null, catalog: new CatalogStore(Db));
            Consumption = new StaffConsumptionHandler(products, new MoneyLedgerRepository(Db), Shifts, unitOfWork, Audit,
                writeTransaction: null, catalog: new CatalogStore(Db));
            Stocktakes = new StocktakeHandler(new StocktakeRepository(Db), products, unitOfWork, Audit);
        }

        public Product Ingredient(string name, decimal stock, decimal cost, IngredientUnitKind? kind = null, string? packName = null, decimal? packSize = null)
        {
            var product = Product.CreateIngredient(name, "g", Admin, kind);
            if (kind is not null)
                product.DefineIngredientUnit(kind.Value, packName, packSize);
            if (stock > 0)
                product.ApplyMovement(StockMovementType.Purchase, stock, Admin, "seed", unitCost: cost);
            Db.Products.Add(product);
            Db.SaveChanges();
            return product;
        }

        public Product Drink(string name, decimal price, bool trackStock = false)
        {
            var product = Product.CreateActive(name, null, null, "مشروبات", "كوب", price, Admin, trackStock: trackStock);
            Db.Products.Add(product);
            Db.SaveChanges();
            return product;
        }

        public void Recipe(Guid drinkId, Guid ingredientId, decimal quantity)
        {
            Db.RecipeLines.Add(RecipeLine.Create(drinkId, ingredientId, quantity));
            Db.SaveChanges();
        }

        public Task<Result<SaleDto>> Sell(Guid drinkId, decimal quantity, string? key = null)
            => Sale.CheckoutCashAsync(new CheckoutCommand(
                Shift.Id, Staff, false, new[] { new SaleLineInput(drinkId, quantity) }, null, null, key));

        public decimal Stock(Guid productId) => Db.Products.Single(p => p.Id == productId).StockQuantity;

        public IReadOnlyList<StockMovement> Movements(Guid productId)
            => Db.StockMovements.Where(m => m.ProductId == productId).ToList();
    }

    [Fact]
    public async Task Sale_of_a_single_ingredient_drink_deducts_the_recipe_and_freezes_its_cost()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);

        var sale = await w.Sell(cappuccino.Id, 2m);

        Assert.True(sale.IsSuccess, sale.Error);
        // Before 1000 g, the recipe says 18 g a cup, two cups is 36 g, after 964 g.
        Assert.Equal(964m, w.Stock(beans.Id));
        var movement = Assert.Single(w.Movements(beans.Id).Where(m => m.Type == StockMovementType.RecipeConsumption));
        Assert.Equal(-36m, movement.QtyDelta);
        Assert.Contains("Sale GS-2026-00001", movement.Reason!);
        // Cost kept by the shop: 18 g x 0.5 = 9 a cup, 18 for the invoice. The customer paid 60.
        var line = w.Sales.Rows.Single().Items.Single();
        Assert.Equal(9m, line.UnitCostSnapshot);
        Assert.Equal(18m, line.Quantity * line.UnitCostSnapshot);
        Assert.Equal(60m, sale.Value!.Total);
    }

    [Fact]
    public async Task Sale_of_a_three_ingredient_drink_deducts_every_line_and_freezes_the_summed_cost()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var milk = w.Ingredient("لبن", 5000m, 0.04m);
        var cup = w.Ingredient("كوب ورقي", 100m, 2m);
        var latte = w.Drink("لاتيه", 30m);
        w.Recipe(latte.Id, beans.Id, 18m);
        w.Recipe(latte.Id, milk.Id, 120m);
        w.Recipe(latte.Id, cup.Id, 1m);

        var sale = await w.Sell(latte.Id, 3m);

        Assert.True(sale.IsSuccess, sale.Error);
        // 3 cups: 54 g of beans, 360 ml of milk, 3 cups.
        Assert.Equal(946m, w.Stock(beans.Id));
        Assert.Equal(4640m, w.Stock(milk.Id));
        Assert.Equal(97m, w.Stock(cup.Id));
        // Cost a cup: 18 x 0.5 + 120 x 0.04 + 1 x 2 = 9 + 4.8 + 2 = 15.8. Three cups: 47.4.
        var line = w.Sales.Rows.Single().Items.Single();
        Assert.Equal(15.8m, line.UnitCostSnapshot);
        Assert.Equal(47.4m, decimal.Round(line.Quantity * line.UnitCostSnapshot, 4));
        Assert.Equal(90m, sale.Value!.Total);
        // One movement per ingredient per invoice, whatever the number of cups: the total is what left the shelf.
        Assert.Equal(-54m, w.Movements(beans.Id).Single(m => m.Type == StockMovementType.RecipeConsumption).QtyDelta);
    }

    [Fact]
    public async Task A_drink_that_names_another_drink_deducts_the_leaves_and_never_the_sub_drink_row()
    {
        var w = new World();
        var lime = w.Ingredient("ليمون", 500m, 0.1m);
        var mix = w.Drink("ميكس", 30m);          // never bought, so its own row is zero
        var mojito = w.Drink("موهيتو", 45m);
        w.Recipe(mix.Id, lime.Id, 20m);
        w.Recipe(mojito.Id, lime.Id, 10m);
        w.Recipe(mojito.Id, mix.Id, 1m);

        var sale = await w.Sell(mojito.Id, 2m);

        Assert.True(sale.IsSuccess, sale.Error);
        // A mojito really uses 10 + 20 = 30 g of lime, so two use 60 g: 500 -> 440.
        Assert.Equal(440m, w.Stock(lime.Id));
        Assert.Equal(0m, w.Stock(mix.Id));
        // Cost a mojito: 30 g x 0.1 = 3.
        Assert.Equal(3m, w.Sales.Rows.Single().Items.Single().UnitCostSnapshot);
    }

    [Fact]
    public async Task Rounding_happens_once_on_the_total_so_seven_cups_consume_exactly_0_776()
    {
        var w = new World();
        var lime = w.Ingredient("ليمون", 100m, 0.1m);
        var mix = w.Drink("ميكس", 30m);
        var cup = w.Drink("كوب ميكس", 60m);
        w.Recipe(mix.Id, lime.Id, 0.333m);
        w.Recipe(cup.Id, mix.Id, 0.333m);

        var sale = await w.Sell(cup.Id, 7m);

        Assert.True(sale.IsSuccess, sale.Error);
        // 7 x 0.333 x 0.333 = 0.776223, rounded once at the end of the walk: 0.776 g.
        Assert.Equal(99.224m, w.Stock(lime.Id));
        Assert.Equal(-0.776m, w.Movements(lime.Id).Single(m => m.Type == StockMovementType.RecipeConsumption).QtyDelta);
    }

    [Fact]
    public async Task An_ingredient_that_arrives_by_the_carton_is_deducted_in_its_base_unit()
    {
        var w = new World();
        var milk = w.Ingredient("لبن", 4000m, 0.03m, IngredientUnitKind.Volume, "كرتونة", 1000m);
        var latte = w.Drink("لاتيه", 45m);
        w.Recipe(latte.Id, milk.Id, 120m);

        var sale = await w.Sell(latte.Id, 2m);

        Assert.True(sale.IsSuccess, sale.Error);
        // Four cartons is 4000 ml; two lattes take 240 ml; 3760 ml left, still counted in millilitres.
        Assert.Equal(3760m, w.Stock(milk.Id));
        Assert.Equal(("كرتونة", 1000m), (milk.PackName!, milk.PackSize!.Value));
        Assert.Equal(-240m, w.Movements(milk.Id).Single(m => m.Type == StockMovementType.RecipeConsumption).QtyDelta);
        // Cost a latte: 120 x 0.03 = 3.6.
        Assert.Equal(3.6m, w.Sales.Rows.Single().Items.Single().UnitCostSnapshot);
    }

    [Fact]
    public async Task A_bulk_ingredient_may_go_negative_when_the_shop_sells_what_it_did_not_count()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 5m, 0.5m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);

        var sale = await w.Sell(cappuccino.Id, 1m);

        Assert.True(sale.IsSuccess, sale.Error);
        // The documented decision (sell and flag): the sale is never blocked by a missing bag. 5 - 18 = -13.
        Assert.Equal(-13m, w.Stock(beans.Id));
    }

    [Fact]
    public async Task A_sellable_can_named_by_a_recipe_stops_the_sale_when_the_shelf_is_empty()
    {
        var w = new World();
        var can = w.Drink("كولا معبأة", 15m, trackStock: true);      // sellable, tracks stock, never bought
        var mojito = w.Drink("موهيتو", 45m);
        w.Recipe(mojito.Id, can.Id, 1m);

        var sale = await w.Sell(mojito.Id, 1m);

        Assert.False(sale.IsSuccess);
        Assert.Contains("كولا معبأة", sale.Error!);
        Assert.Equal(0m, w.Stock(can.Id));
    }

    [Fact]
    public async Task A_staff_take_of_a_drink_deducts_its_ingredients_and_charges_the_shop_its_cost()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cup = w.Ingredient("كوب ورقي", 100m, 2m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);
        w.Recipe(cappuccino.Id, cup.Id, 1m);

        var taken = await w.Consumption.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cappuccino.Id, 2m, null, null));

        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(964m, w.Stock(beans.Id));
        Assert.Equal(98m, w.Stock(cup.Id));
        // Cost a cup 9 + 2 = 11, two cups 22. Charged to the person at 30 a cup: 60.
        var row = w.Db.StaffConsumptions.Single();
        Assert.Equal(11m, row.UnitCost);
        Assert.Equal(22m, row.Cost);
        Assert.Equal(60m, row.Amount);
    }

    [Fact]
    public async Task Reversing_a_staff_take_puts_back_exactly_what_the_entry_took()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cup = w.Ingredient("كوب ورقي", 100m, 2m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);
        w.Recipe(cappuccino.Id, cup.Id, 1m);
        var taken = await w.Consumption.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cappuccino.Id, 2m, null, null));
        Assert.True(taken.IsSuccess, taken.Error);

        var reversed = await w.Consumption.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, "خطأ في التسجيل"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(1000m, w.Stock(beans.Id));
        Assert.Equal(100m, w.Stock(cup.Id));
    }

    /// <summary>
    /// A made drink's own row is not a balance: the sale and the staff take both leave it alone (Sale.cs:310). Reversing
    /// a staff take must leave it alone too, otherwise the reversal invents a cup of stock that no purchase ever brought in.
    /// </summary>
    [Fact]
    public async Task Reversing_a_staff_take_of_a_drink_whose_own_row_tracks_stock_must_not_create_stock()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cappuccino = w.Drink("كابتشينو", 30m, trackStock: true);
        w.Recipe(cappuccino.Id, beans.Id, 18m);
        var taken = await w.Consumption.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cappuccino.Id, 2m, null, null));
        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(0m, w.Stock(cappuccino.Id)); // the take itself leaves the drink's own row alone

        var reversed = await w.Consumption.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, "خطأ في التسجيل"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(1000m, w.Stock(beans.Id));
        Assert.Equal(0m, w.Stock(cappuccino.Id));
    }

    [Fact]
    public async Task A_refund_returns_the_cash_and_keeps_the_ingredients_that_were_poured()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);
        var sale = await w.Sell(cappuccino.Id, 2m);
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(964m, w.Stock(beans.Id));
        Assert.Equal(560m, w.Shift.ExpectedCash);

        var refund = await w.Sale.RefundAsync(sale.Value!.Id, Admin, "العميل غيّر رأيه", returnToStock: true, w.Shift.Id);

        Assert.True(refund.IsSuccess, refund.Error);
        Assert.Equal("Refunded", refund.Value!.Status);
        Assert.Equal(500m, w.Shift.ExpectedCash);
        // The cup was poured: the beans stay consumed, and the drink itself never goes back into stock.
        Assert.Equal(964m, w.Stock(beans.Id));
        Assert.Equal(0m, w.Stock(cappuccino.Id));
        Assert.DoesNotContain(w.Movements(beans.Id), m => m.Type == StockMovementType.SaleReturn);
    }

    [Fact]
    public async Task The_same_idempotency_key_twice_deducts_the_recipe_once()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);

        var first = await w.Sell(cappuccino.Id, 2m, "double-tap-1");
        var second = await w.Sell(cappuccino.Id, 2m, "double-tap-1");

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
        Assert.Single(w.Sales.Rows);
        Assert.Equal(964m, w.Stock(beans.Id));
        Assert.Single(w.Movements(beans.Id).Where(m => m.Type == StockMovementType.RecipeConsumption));
    }

    /// <summary>
    /// A blind count fixes the physical number at the moment the shelf was counted. A drink sold between the start of the
    /// stocktake and its approval has already left the shelf, so approving must reconcile the current balance to the count,
    /// not re-apply a difference measured against the balance at the start.
    /// </summary>
    [Fact]
    public async Task Approving_a_stocktake_after_a_drink_sale_must_not_deduct_the_sale_twice()
    {
        var w = new World();
        var beans = w.Ingredient("بن", 1000m, 0.5m);
        var cappuccino = w.Drink("كابتشينو", 30m);
        w.Recipe(cappuccino.Id, beans.Id, 18m);

        var started = await w.Stocktakes.StartAsync(Admin, true);
        Assert.True(started.IsSuccess, started.Error);

        var sale = await w.Sell(cappuccino.Id, 1m);
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(982m, w.Stock(beans.Id));

        // The shelf was counted after the sale: 982 g. The system also says 982 g, so nothing is missing.
        var counted = await w.Stocktakes.RecordCountsAsync(started.Value!.Id, Admin, true,
            new Dictionary<Guid, decimal> { [beans.Id] = 982m });
        Assert.True(counted.IsSuccess, counted.Error);
        Assert.True((await w.Stocktakes.SubmitAsync(started.Value!.Id, Admin, true)).IsSuccess);
        var approved = await w.Stocktakes.ApproveAsync(started.Value!.Id, Admin, null);

        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal(982m, w.Stock(beans.Id));
    }
}

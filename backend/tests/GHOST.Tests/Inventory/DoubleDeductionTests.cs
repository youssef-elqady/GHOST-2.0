using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Catalog;
using GHOST.Application.Consumption;
using GHOST.Application.Sales;
using GHOST.Application.Seeding;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Proof for the owner's release condition (7 Dec 2026): a product is never deducted twice for the same thing.
///
/// Each test names the repetition it rules out - the same line twice on one invoice, a session item that is also on the
/// request, a retry after a timeout, a retry after the recipe changed, a second reversal - and asserts the stock balance
/// afterwards, not only the reply. A mutation that removed any of the guards below would leave the balance wrong and
/// these tests red.
///
/// Two of the listed shapes cannot happen at all, and the tests say so where they sit:
///  - a refund returning ingredients: RefundAll only ever moves invoice product lines, and an ingredient is never one;
///  - the preparation-step refresh moving stock: PlanPrepStepRefresh returns text only and the seed tool calls SetPrepSteps.
/// A third is refused rather than deduplicated: two lines for the same product on one invoice are rejected outright
/// (Sale.cs:258), so there is no shape in which one invoice deducts a product twice.
/// They are still tested, because "impossible by construction" is exactly what a later edit breaks.
/// </summary>
public sealed class DoubleDeductionTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    // ---------- the repositories a sale needs, kept in memory ----------

    private sealed class Sales : ISaleRepository
    {
        public List<Sale> Rows = new();
        public int Counter;
        public HashSet<Guid> InvoicedSessions = new();

        public Task<Sale?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(s => s.Id == id));
        public Task<Sale?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(s => s.IdempotencyKey == key));
        public Task<bool> SessionIsInvoicedAsync(Guid sessionId, CancellationToken ct = default) => Task.FromResult(InvoicedSessions.Contains(sessionId));
        public Task<string> NextInvoiceNumberAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult($"GS-2026-{++Counter:D5}");
        public Task<IReadOnlyList<Sale>> ListAsync(Guid? shiftId, SaleStatus? status, Guid? createdById, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Sale>>(Rows);
        public Task AddAsync(Sale sale, CancellationToken ct = default)
        {
            Rows.Add(sale);
            if (sale.SessionId is { } session) InvoicedSessions.Add(session);
            return Task.CompletedTask;
        }
    }

    private sealed class Products : IProductRepository
    {
        public Dictionary<Guid, Product> Map = new();

        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Product>>(ids.Where(Map.ContainsKey).Select(i => Map[i]).ToList());
        public Task<Product?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Map.GetValueOrDefault(id));
        public Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string barcode, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(ProductStatus? status, string? search, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Product>>(Map.Values.ToList());
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, int take, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StockMovement>>(Map.TryGetValue(productId, out var p) ? p.Movements.ToList() : new List<StockMovement>());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task<IReadOnlyList<StockMovement>> GetMovementsBySourceAsync(string sourceType, Guid sourceId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StockMovement>>(Map.Values.SelectMany(p => p.Movements).Where(m => m.SourceType == sourceType && m.SourceId == sourceId).ToList());
        public Task AddAsync(Product product, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Shifts : IShiftRepository
    {
        public Shift Shift = null!;
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(Shift.Status == ShiftStatus.Open ? new List<Shift> { Shift } : new List<Shift>());
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(Shift.Status == ShiftStatus.Open ? new List<Shift> { Shift } : new List<Shift>());
        public Task<Shift?> GetWithCashAsync(Guid shiftId, CancellationToken ct = default) => Task.FromResult<Shift?>(Shift);
        public Task<Shift?> GetAsync(Guid shiftId, CancellationToken ct = default) => Task.FromResult<Shift?>(Shift);
        public Task<bool> HandoverExistsAsync(Guid f, Guid t, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Sessions : ISessionRepository
    {
        public Session? One;
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(One?.Id == id ? One : null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Device?>(null);
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session session, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SessionItems : ISessionItemRepository
    {
        public List<SessionItem> Rows = new();
        public Task AddAsync(SessionItem item, CancellationToken ct = default) { Rows.Add(item); return Task.CompletedTask; }
        public Task<SessionItem?> GetAsync(Guid itemId, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(i => i.Id == itemId));
        public Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => i.SessionId == sessionId && !i.IsRemoved).ToList());
        // The till's drinks-only page; this fake holds no session state, so it returns every unremoved row.
        public Task<IReadOnlyList<SessionItem>> ListUnchargedFromCancelledAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => !i.IsRemoved).ToList());
        public Task<IReadOnlyList<SessionItem>> GetManyAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => itemIds.Contains(i.Id)).ToList());
    }

    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) { }
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private sealed class Tx : IWriteTransaction
    {
        public bool SupportsLocks => true;
        public bool IsOpen => false;
        public Task BeginAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<KeyLockResult> AcquireKeyLockAsync(string resource, CancellationToken ct = default) => Task.FromResult(KeyLockResult.Acquired);
        public Task LockShiftAsync(Guid shiftId, CancellationToken ct = default) => Task.CompletedTask;
        public Task LockProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task RollbackAsync() => Task.CompletedTask;
    }

    /// <summary>The real catalog shape: lines, and the venue's approval that lets a sale read them.</summary>
    private sealed class RecipeCatalog : ICatalogStore
    {
        public List<RecipeLine> Lines = new();
        public HashSet<Guid> Approved = new();
        public void Approve(Product drink) { drink.MarkRecipeDraft(); drink.ApproveRecipe(Admin); Approved.Add(drink.Id); }
        public Task<IReadOnlyList<RecipeLine>> GetRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(Lines.Where(l => productIds.Contains(l.ProductId) && l.IsActive).ToList());
        public Task<IReadOnlyList<RecipeLine>> GetApprovedRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeLine>>(Lines.Where(l => productIds.Contains(l.ProductId) && l.IsActive && Approved.Contains(l.ProductId)).ToList());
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

    private sealed class World
    {
        public Sales Sales = new();
        public Products Products = new();
        public Shifts Shifts = new();
        public SessionItems Items = new();
        public Sessions SessionRepo = new();
        public RecipeCatalog Catalog = new();
        public SaleHandler Handler;
        public Product Cola = null!;

        public World()
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 7));
            Shifts.Shift = day.OpenShift(Staff, 200m);
            Cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
            Cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "رصيد", unitCost: 12m);
            Products.Map[Cola.Id] = Cola;
            Handler = new SaleHandler(Sales, Products, Shifts, SessionRepo, new Uow(), new Audit(), StockGates.Open, null, null, Items, null, new Tx(), Catalog);
        }

        /// <summary>A made drink with an approved recipe: it deducts its ingredients and never its own row.</summary>
        public Product Drink(string name, decimal price, params (Product Ingredient, decimal Qty)[] recipe)
        {
            var drink = Product.CreateActive(name, null, null, "مشروبات", "كوب", price, Admin, trackStock: false);
            Products.Map[drink.Id] = drink;
            foreach (var (ingredient, qty) in recipe)
            {
                Products.Map[ingredient.Id] = ingredient;
                Catalog.Lines.Add(RecipeLine.Create(drink.Id, ingredient.Id, qty));
            }
            Catalog.Approve(drink);
            return drink;
        }

        public Product Ingredient(string name, string unit, decimal stock, decimal cost)
        {
            var ingredient = Product.CreateIngredient(name, unit, Admin);
            ingredient.ApplyMovement(StockMovementType.Purchase, stock, Admin, "رصيد", unitCost: cost);
            Products.Map[ingredient.Id] = ingredient;
            return ingredient;
        }

        public CheckoutCommand Command(params SaleLineInput[] lines) => new(Shifts.Shift.Id, Staff, false, lines, null, null, Guid.NewGuid().ToString("N"));
        public CheckoutCommand Command(string key, Guid? session, params SaleLineInput[] lines) => new(Shifts.Shift.Id, Staff, false, lines, session, null, key);
        public CheckoutCommand Command(Guid shiftId, Guid carriedItemId, params SaleLineInput[] lines)
            => new(shiftId, Staff, false, lines, null, null, Guid.NewGuid().ToString("N"), CarriedItemIds: new[] { carriedItemId });
    }

    // ---------- one invoice ----------

    [Fact]
    public async Task A_product_listed_twice_on_one_invoice_is_refused_and_takes_nothing()
    {
        var w = new World();

        // Sale.CheckoutCash refuses a repeated product outright (Sale.cs:258), so there is no shape in which one invoice
        // can deduct the same product twice. The test holds that guard in place: if it were removed, the second line
        // would deduct a second time and this test would see stock move.
        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(w.Cola.Id, 1), new SaleLineInput(w.Cola.Id, 2)));

        Assert.False(sale.IsSuccess);
        Assert.Contains("only once per invoice", sale.Error);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Empty(w.Cola.Movements.Where(m => m.Type == StockMovementType.Sale));
        Assert.Empty(w.Sales.Rows);
    }

    [Fact]
    public async Task A_recipe_drink_listed_twice_on_one_invoice_is_refused_and_takes_no_ingredient()
    {
        var w = new World();
        var beans = w.Ingredient("بن", "جم", 1000m, 0.5m);
        var coffee = w.Drink("قهوة تركي", 30m, (beans, 10m));

        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(coffee.Id, 1), new SaleLineInput(coffee.Id, 1)));

        Assert.False(sale.IsSuccess);
        Assert.Contains("only once per invoice", sale.Error);
        Assert.Equal(1000m, beans.StockQuantity);
        Assert.DoesNotContain(beans.Movements, m => m.Type == StockMovementType.RecipeConsumption);
    }

    [Fact]
    public async Task A_session_item_that_is_also_on_the_request_is_deducted_once_for_the_sum()
    {
        var w = new World();
        var session = new Session(w.Shifts.Shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        session.CompleteSession(w.Shifts.Shift.Id);
        w.SessionRepo.One = session;
        w.Items.Rows.Add(new SessionItem(session.Id, w.Cola.Id, 1, Staff));

        var sale = await w.Handler.CheckoutCashAsync(w.Command("session-plus-line", session.Id, new SaleLineInput(w.Cola.Id, 1)));

        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(8m, w.Cola.StockQuantity);
        var lines = sale.Value!.Items.Where(i => i.ItemType == "Product").ToList();
        Assert.Single(lines);
        Assert.Equal(2m, lines[0].Quantity);
    }

    [Fact]
    public async Task A_drink_a_cancelled_session_kept_is_charged_by_one_invoice_only()
    {
        var w = new World();
        var session = new Session(w.Shifts.Shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        session.CancelSession(w.Shifts.Shift.Id, "العميل مشي");
        w.SessionRepo.One = session;
        var kept = new SessionItem(session.Id, w.Cola.Id, 1, Staff);
        w.Items.Rows.Add(kept);

        // The invoice charges the drink the cancelled session kept, and settles it in the same save (SaleHandler.cs:468).
        var first = await w.Handler.CheckoutCashAsync(w.Command(w.Shifts.Shift.Id, kept.Id, new SaleLineInput(w.Cola.Id, 1)));
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(9m, w.Cola.StockQuantity);
        Assert.True(kept.IsRemoved);

        // Charging it a second time is refused outright: a settled drink is no longer on the carried list, and a second
        // invoice can never take the same unit off the shelf twice (SaleHandler.LoadCarriedItemsAsync).
        var second = await w.Handler.CheckoutCashAsync(w.Command(w.Shifts.Shift.Id, kept.Id, new SaleLineInput(w.Cola.Id, 1)));
        Assert.False(second.IsSuccess);
        Assert.Contains("already charged", second.Error);
        Assert.Equal(9m, w.Cola.StockQuantity);
        Assert.Single(w.Sales.Rows);
    }

    // ---------- a retry ----------

    [Fact]
    public async Task A_retry_with_the_same_key_after_the_recipe_changed_deducts_nothing_more()
    {
        var w = new World();
        var beans = w.Ingredient("بن", "جم", 1000m, 0.5m);
        var coffee = w.Drink("قهوة تركي", 30m, (beans, 10m));

        var first = await w.Handler.CheckoutCashAsync(w.Command("retry-1", null, new SaleLineInput(coffee.Id, 1)));
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(990m, beans.StockQuantity);

        // The venue edits the recipe between the sale and the retry. A retry is not a new sale: it must not re-read the
        // recipe and take 30 g more.
        w.Catalog.Lines.Single(l => l.ProductId == coffee.Id && l.IngredientId == beans.Id).SetQuantity(30m);
        var retry = await w.Handler.CheckoutCashAsync(w.Command("retry-1", null, new SaleLineInput(coffee.Id, 1)));

        Assert.True(retry.IsSuccess, retry.Error);
        Assert.Equal(first.Value!.Id, retry.Value!.Id);
        Assert.Equal(990m, beans.StockQuantity);
        Assert.Single(w.Sales.Rows);
        Assert.Single(beans.Movements.Where(m => m.Type == StockMovementType.RecipeConsumption));
    }

    // ---------- a refund ----------

    [Fact]
    public async Task A_refund_never_returns_a_made_drink_nor_its_ingredients()
    {
        var w = new World();
        var beans = w.Ingredient("بن", "جم", 1000m, 0.5m);
        var coffee = w.Drink("قهوة تركي", 30m, (beans, 10m));
        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(coffee.Id, 2)));
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(980m, beans.StockQuantity);

        var refund = await w.Handler.RefundAsync(sale.Value!.Id, Admin, "طلب العميل", true, w.Shifts.Shift.Id);

        Assert.True(refund.IsSuccess, refund.Error);
        // The ingredients were used: a refund is waste, not a return (owner's rule). The drink's own row was never a
        // balance, so it does not come back either.
        Assert.Equal(980m, beans.StockQuantity);
        Assert.Equal(0m, coffee.StockQuantity);
        Assert.DoesNotContain(beans.Movements, m => m.Type == StockMovementType.SaleReturn);
        Assert.DoesNotContain(coffee.Movements, m => m.Type == StockMovementType.SaleReturn);
    }

    [Fact]
    public async Task A_refund_returns_a_ready_product_once_and_a_second_refund_changes_nothing()
    {
        var w = new World();
        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(w.Cola.Id, 2)));
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(8m, w.Cola.StockQuantity);

        var first = await w.Handler.RefundAsync(sale.Value!.Id, Admin, "مرتجع", true, w.Shifts.Shift.Id);
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(10m, w.Cola.StockQuantity);

        var second = await w.Handler.RefundAsync(sale.Value!.Id, Admin, "مرتجع", true, w.Shifts.Shift.Id);
        Assert.False(second.IsSuccess);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Single(w.Cola.Movements.Where(m => m.Type == StockMovementType.SaleReturn));
    }

    // ---------- staff consumption, on a real (in-memory) database ----------

    private static (GHOSTDbContext db, StaffConsumptionHandler handler) StaffWorld()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "staff", FullName = "موظف" });
        var handler = new StaffConsumptionHandler(
            new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            StockGates.Open, audit: null, writeTransaction: null, catalog: new CatalogStore(db));
        return (db, handler);
    }

    [Fact]
    public async Task A_mixed_cup_taken_once_deducts_each_component_exactly_once()
    {
        var (db, handler) = StaffWorld();
        await using var _ = db;
        var mango = Product.CreateIngredient("مانجو", "جم", Admin);
        mango.ApplyMovement(StockMovementType.Purchase, 1000m, Admin, "رصيد", unitCost: 0.2m);
        var mint = Product.CreateIngredient("نعناع", "جم", Admin);
        mint.ApplyMovement(StockMovementType.Purchase, 500m, Admin, "رصيد", unitCost: 0.1m);
        var juice = Product.CreateActive("عصير مانجو", null, null, "عصائر", "كوب", 40m, Admin, trackStock: false);
        var mix = Product.CreateActive("ميكس", null, null, "ميكسات", "كوب", 55m, Admin, trackStock: false);
        db.Products.AddRange(mango, mint, juice, mix);
        // The mixed cup names another drink: the take must walk down to mango and mint, once each.
        db.RecipeLines.Add(RecipeLine.Create(juice.Id, mango.Id, 100m));
        db.RecipeLines.Add(RecipeLine.Create(mix.Id, juice.Id, 0.5m));
        db.RecipeLines.Add(RecipeLine.Create(mix.Id, mint.Id, 10m));
        // A staff take now reads the same approved view a sale does (StaffConsumptionHandler.RecordLockedAsync), so both
        // drinks are approved here; an unapproved recipe deducts nothing anywhere.
        juice.MarkRecipeDraft(); juice.ApproveRecipe(Admin);
        mix.MarkRecipeDraft(); mix.ApproveRecipe(Admin);
        await db.SaveChangesAsync();

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, mix.Id, 2m, null, null, "take-1"));

        Assert.True(taken.IsSuccess, taken.Error);
        // Two mixed cups: half a juice each = 1 juice = 100 g of mango, and 20 g of mint. Once, not twice.
        Assert.Equal(900m, mango.StockQuantity);
        Assert.Equal(480m, mint.StockQuantity);
        Assert.Equal(0m, juice.StockQuantity);
        Assert.Equal(0m, mix.StockQuantity);
        Assert.Single(db.StockMovements.Where(m => m.ProductId == mango.Id && m.Type == StockMovementType.RecipeConsumption));
        Assert.Equal(-100m, db.StockMovements.Single(m => m.ProductId == mango.Id && m.Type == StockMovementType.RecipeConsumption).QtyDelta);
    }

    [Fact]
    public async Task A_staff_take_retried_and_then_reversed_restores_exactly_what_was_taken()
    {
        var (db, handler) = StaffWorld();
        await using var _ = db;
        var mango = Product.CreateIngredient("مانجو", "جم", Admin);
        mango.ApplyMovement(StockMovementType.Purchase, 1000m, Admin, "رصيد", unitCost: 0.2m);
        var juice = Product.CreateActive("عصير مانجو", null, null, "عصائر", "كوب", 40m, Admin, trackStock: false);
        db.Products.AddRange(mango, juice);
        db.RecipeLines.Add(RecipeLine.Create(juice.Id, mango.Id, 100m));
        juice.MarkRecipeDraft(); juice.ApproveRecipe(Admin);
        await db.SaveChangesAsync();

        var first = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, juice.Id, 2m, null, null, "tap-9"));
        var replay = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, juice.Id, 2m, null, null, "tap-9"));
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(first.Value!.Id, replay.Value!.Id);
        Assert.Equal(800m, mango.StockQuantity); // 200 g once, not 400

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, first.Value.Id, "خطأ"));
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(1000m, mango.StockQuantity);

        var again = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, first.Value.Id, "خطأ"));
        Assert.False(again.IsSuccess);
        Assert.Equal(1000m, mango.StockQuantity);
    }

    /// <summary>
    /// The reversal may only put back what the take moved. It used to return the product's own row whenever the product
    /// tracks stock, while the take moved that row only when the product had no recipe - so a product that tracked stock
    /// and later got a recipe (a can that becomes a mixed cup; SetTrackStockAsync refuses only the other order) had a unit
    /// invented on every reversal. Found here on 0d25fa1 and fixed in 5068f69 ("Staff drink reversal: put back only what
    /// the take moved"); this test holds the fix in place.
    /// </summary>
    [Fact]
    public async Task A_reversal_does_not_return_a_unit_the_take_never_took_from_the_products_own_row()
    {
        var (db, handler) = StaffWorld();
        await using var _ = db;
        var beans = Product.CreateIngredient("بن", "جم", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000m, Admin, "رصيد", unitCost: 0.5m);
        // Tracked first, recipe added afterwards: exactly the order SetTrackStockAsync still allows.
        var can = Product.CreateActive("كانز", null, null, "مشروبات", "علبة", 20m, Admin, trackStock: true);
        can.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "رصيد", unitCost: 6m);
        db.Products.AddRange(beans, can);
        db.RecipeLines.Add(RecipeLine.Create(can.Id, beans.Id, 10m));
        can.MarkRecipeDraft(); can.ApproveRecipe(Admin);
        await db.SaveChangesAsync();

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, can.Id, 1m, null, null, "take-can"));
        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(10m, can.StockQuantity); // the take did not move the product's own row: it is a made item now
        Assert.Equal(990m, beans.StockQuantity);

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, "خطأ"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(1000m, beans.StockQuantity);  // the ingredient comes back: an admin reversal returns what the take used
        Assert.Equal(10m, can.StockQuantity);      // and its own row does not gain a unit that never left
    }

    // ---------- an intake, then what the sale takes out of it ----------

    [Fact]
    public async Task An_intake_raises_the_balance_and_a_sale_takes_only_what_the_recipe_poured()
    {
        var w = new World();
        // No opening balance: the only way this ingredient arrives is the receipt below, the same rule the admin's
        // intake uses (StockReceipt.Receive), so the balance is the movements and not a number the handler kept.
        var beans = Product.CreateIngredient("بن", "جم", Admin);
        w.Products.Map[beans.Id] = beans;
        var coffee = w.Drink("قهوة تركي", 30m, (beans, 10m));
        Assert.Equal(0m, beans.StockQuantity);

        // 1000 g at 0.10 is 100 out of the 200 the drawer holds: the intake itself must fit the till.
        StockReceipt.Receive(w.Shifts.Shift, Staff, "مورد", new[] { new StockReceipt.Line(beans, 1000m, 0.10m, null) });
        Assert.Equal(1000m, beans.StockQuantity);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash);

        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(coffee.Id, 2)));

        Assert.True(sale.IsSuccess, sale.Error);
        // 1000 g in, two cups at 10 g out: one movement for the whole line, not one per cup.
        Assert.Equal(980m, beans.StockQuantity);
        var poured = Assert.Single(beans.Movements.Where(m => m.Type == StockMovementType.RecipeConsumption));
        Assert.Equal(-20m, poured.QtyDelta);
        Assert.Single(beans.Movements.Where(m => m.Type == StockMovementType.Purchase));
    }

    [Fact]
    public async Task Two_sales_of_the_same_drink_each_take_their_own_ingredients_once()
    {
        var w = new World();
        var beans = w.Ingredient("بن", "جم", 1000m, 0.5m);
        var coffee = w.Drink("قهوة تركي", 30m, (beans, 10m));

        var first = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(coffee.Id, 1)));
        var second = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(coffee.Id, 1)));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Equal(980m, beans.StockQuantity);
        // One movement per invoice, each -10: the second sale does not take the first sale's cup again.
        var poured = beans.Movements.Where(m => m.Type == StockMovementType.RecipeConsumption).ToList();
        Assert.Equal(2, poured.Count);
        Assert.All(poured, m => Assert.Equal(-10m, m.QtyDelta));
        Assert.NotEqual(first.Value!.Id, second.Value!.Id);
    }

    [Fact]
    public async Task An_ingredient_reached_twice_inside_one_recipe_is_taken_once_for_the_sum()
    {
        var w = new World();
        var mango = w.Ingredient("مانجو", "جم", 1000m, 0.2m);
        var juice = w.Drink("عصير مانجو", 40m, (mango, 100m));
        // A diamond inside one cup: it names the juice and also mango directly, so mango is reached by two paths.
        var mix = Product.CreateActive("ميكس", null, null, "ميكسات", "كوب", 55m, Admin, trackStock: false);
        w.Products.Map[mix.Id] = mix;
        w.Catalog.Lines.Add(RecipeLine.Create(mix.Id, juice.Id, 0.5m));
        w.Catalog.Lines.Add(RecipeLine.Create(mix.Id, mango.Id, 50m));
        w.Catalog.Approve(mix);

        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(mix.Id, 1)));

        Assert.True(sale.IsSuccess, sale.Error);
        // Half a juice is 50 g plus the 50 g the cup names directly: 100 g, in one movement, once.
        Assert.Equal(900m, mango.StockQuantity);
        var poured = Assert.Single(mango.Movements.Where(m => m.Type == StockMovementType.RecipeConsumption));
        Assert.Equal(-100m, poured.QtyDelta);
    }

    [Fact]
    public async Task A_can_that_is_sold_and_poured_is_refused_when_the_shelf_cannot_cover_the_recipe()
    {
        var w = new World();
        // A can keeps one stock row for both lives: sold on its own and poured into a cup. It may not go negative, so a
        // recipe that needs more than the shelf holds is refused outright - and nothing is deducted by the refusal.
        var can = Product.CreateActive("كانز", null, null, "مشروبات", "علبة", 20m, Admin, trackStock: true);
        can.ApplyMovement(StockMovementType.Purchase, 1, Admin, "رصيد", unitCost: 6m);
        w.Products.Map[can.Id] = can;
        var cup = Product.CreateActive("ميكس كانز", null, null, "ميكسات", "كوب", 55m, Admin, trackStock: false);
        w.Products.Map[cup.Id] = cup;
        w.Catalog.Lines.Add(RecipeLine.Create(cup.Id, can.Id, 2m));
        w.Catalog.Approve(cup);

        var sale = await w.Handler.CheckoutCashAsync(w.Command(new SaleLineInput(cup.Id, 1)));

        Assert.False(sale.IsSuccess);
        Assert.Contains("Insufficient stock", sale.Error);
        Assert.Equal(1m, can.StockQuantity);
        Assert.DoesNotContain(can.Movements, m => m.Type == StockMovementType.RecipeConsumption);
    }

    // ---------- the seed's preparation-step refresh ----------

    [Fact]
    public async Task Refreshing_prep_steps_touches_no_stock_no_recipe_and_no_price()
    {
        var (db, handler) = StaffWorld();
        await using var _ = db;
        var beans = Product.CreateIngredient("بن", "جم", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000m, Admin, "رصيد", unitCost: 0.5m);
        var coffee = Product.CreateActive("قهوة تركي", null, null, "مشروبات ساخنة", "كوب", 30m, Admin, trackStock: false);
        coffee.SetPrepSteps("الخطوات القديمة");
        db.Products.AddRange(beans, coffee);
        db.RecipeLines.Add(RecipeLine.Create(coffee.Id, beans.Id, 10m));
        await db.SaveChangesAsync();

        var seed = VenueSeedPlanner.Parse("""
        {
          "version": 1,
          "products": [ { "name": "قهوة تركي", "category": "مشروبات ساخنة", "unit": "كوب", "price": 30, "trackStock": false, "prepSteps": "الخطوات الجديدة" } ],
          "recipes":  [ { "product": "قهوة تركي", "ingredient": "بن", "quantity": 50 } ]
        }
        """);
        var refresh = VenueSeedPlanner.PlanPrepStepRefresh(seed, new Dictionary<string, string?> { ["قهوة تركي"] = coffee.PrepSteps });

        Assert.Single(refresh);
        // The plan carries text only: it cannot carry a quantity or a stock change.
        Assert.Equal(new[] { "Name", "Text" }, typeof(PrepStepRefresh).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray());

        coffee.SetPrepSteps(refresh[0].Text);
        await db.SaveChangesAsync();

        Assert.Equal("الخطوات الجديدة", coffee.PrepSteps);
        Assert.Equal(1000m, beans.StockQuantity);          // no stock moved
        Assert.Equal(30m, coffee.SalePrice);               // no price changed
        Assert.Equal(10m, db.RecipeLines.Single().Quantity); // the file's 50 g was not applied: a refresh is text only
    }
}

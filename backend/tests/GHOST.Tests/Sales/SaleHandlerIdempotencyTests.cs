using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sales;

/// <summary>Proof for: repeating a checkout never charges, discounts or decrements stock twice.</summary>
public sealed class SaleHandlerIdempotencyTests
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
            => Task.FromResult<IReadOnlyList<StockMovement>>(new List<StockMovement>());

        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product product, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Shifts : IShiftRepository
    {
        public Shift Shift = null!;
        public Dictionary<Guid, Shift> OtherOpenShifts = new();

        public List<Shift> ExtraAdminShifts = new();

        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
        {
            var list = new List<Shift>();
            if (Shift.Status == ShiftStatus.Open) list.Add(Shift);
            list.AddRange(ExtraAdminShifts.Where(s => s.Status == ShiftStatus.Open));
            return Task.FromResult<IReadOnlyList<Shift>>(list);
        }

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

    private sealed class Rejections : IRejectionAudit
    {
        public List<string> Actions = new();
        public List<(string Action, string? EntityId, string Reason)> Records = new();
        public Task RecordAsync(Guid? actorUserId, string action, string entityType, string? entityId, string reason, CancellationToken ct = default)
        { Actions.Add(action); Records.Add((action, entityId, reason)); return Task.CompletedTask; }
    }

    private sealed class Uow : IUnitOfWork
    {
        public int Saves;
        public Action? OnSave;

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            OnSave?.Invoke();
            return Task.FromResult(1);
        }
    }

    private sealed class RecordingTx : IWriteTransaction
    {
        public bool SupportsLocks => true;
        public bool IsOpen => Calls.Contains("begin") && !Calls.Contains("commit") && !Calls.Contains("rollback");
        public List<string> Calls = new();
        public KeyLockResult KeyResult = KeyLockResult.Acquired;
        public Exception? CommitError;
        public Task BeginAsync(CancellationToken ct = default) { Calls.Add("begin"); return Task.CompletedTask; }
        public Task<KeyLockResult> AcquireKeyLockAsync(string resource, CancellationToken ct = default) { Calls.Add("key"); return Task.FromResult(KeyResult); }
        public Task LockShiftAsync(Guid shiftId, CancellationToken ct = default) { Calls.Add("shift"); return Task.CompletedTask; }
        public Task LockProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) { Calls.Add("products"); return Task.CompletedTask; }
        public Task CommitAsync(CancellationToken ct = default) { Calls.Add("commit"); return CommitError is null ? Task.CompletedTask : Task.FromException(CommitError); }
        public Task RollbackAsync() { Calls.Add("rollback"); return Task.CompletedTask; }
    }

    private sealed class World
    {
        public RecordingTx Tx = new();
        public Sales Sales = new();
        public Products Products = new();
        public Shifts Shifts = new();
        public Audit Audit = new();
        public Rejections Rejections = new();
        public Uow Uow = new();
        public Product Cola;
        public SaleHandler Handler;

        public World()
        {
            var day = new BusinessDay(new DateOnly(2026, 11, 21));
            Shifts.Shift = day.OpenShift(Staff, 100m);
            Cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);
            Cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 12m);
            Products.Map[Cola.Id] = Cola;
            Handler = new SaleHandler(Sales, Products, Shifts, new NoSessions(), Uow, Audit, StockGates.Open, Rejections, writeTransaction: Tx);
        }

        public CheckoutCommand Command(string? key, DiscountRequest? discount = null, bool admin = false) => new(
            Shifts.Shift.Id, admin ? Admin : Staff, admin,
            new[] { new SaleLineInput(Cola.Id, 3) }, null, discount, key);
    }

    private sealed class RecipeCatalog : GHOST.Application.Catalog.ICatalogStore
    {
        public List<RecipeLine> Lines = new();
        // Owner, 6 Dec 2026: a recipe deducts only after it is approved in the venue; a draft deducts nothing.
        public HashSet<Guid> Approved = new();
        public void Approve(Product drink)
        {
            drink.MarkRecipeDraft();
            drink.ApproveRecipe(Admin);
            Approved.Add(drink.Id);
        }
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

    [Fact]
    public async Task Checkout_OfARecipeDrink_SnapshotsTheIngredientCost_SoProfitIsNotOverstated()
    {
        var w = new World();
        var beans = Product.CreateIngredient("Beans", "g", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000, Admin, "seed", unitCost: 0.5m);
        var milk = Product.CreateIngredient("Milk", "ml", Admin);
        milk.ApplyMovement(StockMovementType.Purchase, 5000, Admin, "seed", unitCost: 0.04m);
        var cup = Product.CreateIngredient("Cup", "pc", Admin);
        cup.ApplyMovement(StockMovementType.Purchase, 100, Admin, "seed", unitCost: 2m);
        var coffee = Product.CreateActive("Iced coffee", null, null, "Cold", "cup", 40m, Admin, trackStock: false);
        foreach (var p in new[] { beans, milk, cup, coffee }) w.Products.Map[p.Id] = p;
        var catalog = new RecipeCatalog();
        catalog.Lines.Add(RecipeLine.Create(coffee.Id, beans.Id, 10m));
        catalog.Lines.Add(RecipeLine.Create(coffee.Id, milk.Id, 120m));
        catalog.Lines.Add(RecipeLine.Create(coffee.Id, cup.Id, 1m));
        catalog.Approve(coffee);
        var handler = new SaleHandler(w.Sales, w.Products, w.Shifts, new NoSessions(), w.Uow, w.Audit, StockGates.Open, w.Rejections, writeTransaction: w.Tx, catalog: catalog);

        var result = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(coffee.Id, 2), new SaleLineInput(w.Cola.Id, 1) }, null, null, "recipe-cost-1"));

        Assert.True(result.IsSuccess, result.Error);
        var items = w.Sales.Rows.Single().Items;
        // 10 g x 0.5 + 120 ml x 0.04 + 1 cup x 2 = 5 + 4.8 + 2 = 11.8 per drink.
        Assert.Equal(11.8m, items.Single(i => i.ProductId == coffee.Id).UnitCostSnapshot);
        // A product with no recipe keeps its own purchase cost.
        Assert.Equal(12m, items.Single(i => i.ProductId == w.Cola.Id).UnitCostSnapshot);
        // The ingredients really left stock.
        Assert.Equal(980m, beans.StockQuantity);
        Assert.Equal(4760m, milk.StockQuantity);
        Assert.Equal(98m, cup.StockQuantity);
    }

    /// <summary>
    /// One stock row for a can that is both sold on its own and poured into drinks (owner's rule, 3 Dec 2026):
    /// a drink deducts one can from the same product row that a direct sale deducts from, and both are visible
    /// in the movements as different reasons.
    /// </summary>
    [Fact]
    public async Task A_drink_that_pours_a_sellable_can_deducts_one_from_that_same_stock_row()
    {
        var w = new World();
        var colaCan = Product.CreateActive("Soda can", null, null, "Drinks", "can", 15m, Admin);
        colaCan.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 6m);
        var mint = Product.CreateIngredient("Mint", "g", Admin);
        mint.ApplyMovement(StockMovementType.Purchase, 500, Admin, "seed", unitCost: 0.1m);
        var mojito = Product.CreateActive("Mojito", null, null, "Mojito", "cup", 45m, Admin, trackStock: false);
        foreach (var p in new[] { colaCan, mint, mojito }) w.Products.Map[p.Id] = p;
        var catalog = new RecipeCatalog();
        catalog.Lines.Add(RecipeLine.Create(mojito.Id, colaCan.Id, 1m));
        catalog.Lines.Add(RecipeLine.Create(mojito.Id, mint.Id, 10m));
        catalog.Approve(mojito);
        var handler = new SaleHandler(w.Sales, w.Products, w.Shifts, new NoSessions(), w.Uow, w.Audit, StockGates.Open, w.Rejections, writeTransaction: w.Tx, catalog: catalog);

        var drink = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(mojito.Id, 1) }, null, null, "can-in-recipe-1"));
        Assert.True(drink.IsSuccess, drink.Error);
        Assert.Equal(9m, colaCan.StockQuantity);

        var can = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(colaCan.Id, 1) }, null, null, "can-alone-1"));
        Assert.True(can.IsSuccess, can.Error);
        Assert.Equal(8m, colaCan.StockQuantity);
        // The can is charged at its sale price when sold alone, and it is the same stock row either way.
        Assert.Equal(15m, can.Value!.Total);
        // The drink's frozen cost counts the whole can (6) plus the mint (1).
        var drinkItem = w.Sales.Rows.First(s => s.Items.Any(i => i.ProductId == mojito.Id)).Items.Single(i => i.ProductId == mojito.Id);
        Assert.Equal(7m, drinkItem.UnitCostSnapshot);
        // Both deductions are on the can row, and each says why.
        var canMovements = colaCan.Movements.Where(m => m.Type is StockMovementType.RecipeConsumption or StockMovementType.Sale).ToList();
        Assert.Contains(canMovements, m => m.Type == StockMovementType.RecipeConsumption && m.QtyDelta == -1m);
        Assert.Contains(canMovements, m => m.Type == StockMovementType.Sale && m.QtyDelta == -1m);
    }

    /// <summary>
    /// A made drink whose own product row still says "track stock" (the intake screen refuses made items on purpose, so
    /// that row can only be empty or wrong). The sale must go through on the recipe alone: the drink's row never moves,
    /// the ingredients do. Without the made flag on the line, the empty row refuses the sale of a drink that is fine.
    /// </summary>
    [Fact]
    public async Task A_made_drink_whose_row_tracks_stock_is_sold_without_moving_its_own_row()
    {
        var w = new World();
        var beans = Product.CreateIngredient("Beans", "g", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000, Admin, "seed", unitCost: 0.5m);
        var coffee = Product.CreateActive("Iced coffee", null, null, "Cold", "cup", 40m, Admin); // trackStock stays on
        w.Products.Map[beans.Id] = beans;
        w.Products.Map[coffee.Id] = coffee;
        var catalog = new RecipeCatalog();
        catalog.Lines.Add(RecipeLine.Create(coffee.Id, beans.Id, 10m));
        catalog.Approve(coffee);
        var handler = new SaleHandler(w.Sales, w.Products, w.Shifts, new NoSessions(), w.Uow, w.Audit, StockGates.Open, w.Rejections, writeTransaction: w.Tx, catalog: catalog);

        var result = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(coffee.Id, 2) }, null, null, "made-row-1"));

        Assert.True(result.IsSuccess, result.Error);
        // The beans left the shelf; the drink's own row did not move.
        Assert.Equal(980m, beans.StockQuantity);
        Assert.Equal(0m, coffee.StockQuantity);
        Assert.DoesNotContain(coffee.Movements, m => m.Type == StockMovementType.Sale);
        // The recipe cost is still frozen on the line: 10 g x 0.5 = 5 per drink.
        Assert.Equal(5m, w.Sales.Rows.Single().Items.Single(i => i.ProductId == coffee.Id).UnitCostSnapshot);
    }

    [Fact]
    public async Task A_drink_is_refused_with_a_clear_message_when_the_sellable_can_has_no_stock()
    {
        var w = new World();
        var colaCan = Product.CreateActive("Soda can", null, null, "Drinks", "can", 15m, Admin);
        var mojito = Product.CreateActive("Mojito", null, null, "Mojito", "cup", 45m, Admin, trackStock: false);
        foreach (var p in new[] { colaCan, mojito }) w.Products.Map[p.Id] = p;
        var catalog = new RecipeCatalog();
        catalog.Lines.Add(RecipeLine.Create(mojito.Id, colaCan.Id, 1m));
        catalog.Approve(mojito);
        var handler = new SaleHandler(w.Sales, w.Products, w.Shifts, new NoSessions(), w.Uow, w.Audit, StockGates.Open, w.Rejections, writeTransaction: w.Tx, catalog: catalog);

        var result = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(mojito.Id, 1) }, null, null, "can-short-1"));

        Assert.False(result.IsSuccess);
        Assert.Contains("Soda can", result.Error!);
        Assert.Equal(0m, colaCan.StockQuantity);
    }

    /// <summary>
    /// Owner, 6 Dec 2026: a recipe loads as a DRAFT and deducts nothing until the venue weighs, tastes and approves it.
    /// The draft sale takes no ingredient out of stock and freezes no recipe cost; after approval the same sale deducts.
    /// </summary>
    [Fact]
    public async Task A_draft_recipe_deducts_nothing_until_it_is_approved()
    {
        var w = new World();
        var beans = Product.CreateIngredient("Beans", "g", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000, Admin, "seed", unitCost: 0.5m);
        var coffee = Product.CreateActive("Iced coffee", null, null, "Cold", "cup", 40m, Admin, trackStock: false);
        w.Products.Map[beans.Id] = beans;
        w.Products.Map[coffee.Id] = coffee;
        var catalog = new RecipeCatalog();
        catalog.Lines.Add(RecipeLine.Create(coffee.Id, beans.Id, 10m));
        coffee.MarkRecipeDraft(); // the importer's state: lines exist, nothing approved yet
        var handler = new SaleHandler(w.Sales, w.Products, w.Shifts, new NoSessions(), w.Uow, w.Audit, StockGates.Open, w.Rejections, writeTransaction: w.Tx, catalog: catalog);

        var draft = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(coffee.Id, 2) }, null, null, "draft-recipe-1"));

        Assert.True(draft.IsSuccess, draft.Error);
        Assert.Equal(1000m, beans.StockQuantity); // the draft took nothing out of stock
        Assert.Equal(0m, w.Sales.Rows.Single().Items.Single(i => i.ProductId == coffee.Id).UnitCostSnapshot); // no recipe cost frozen

        catalog.Approve(coffee);
        var approved = await handler.CheckoutCashAsync(new CheckoutCommand(
            w.Shifts.Shift.Id, Staff, false, new[] { new SaleLineInput(coffee.Id, 1) }, null, null, "approved-recipe-1"));

        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal(990m, beans.StockQuantity); // one drink x 10 g
        Assert.Equal(5m, w.Sales.Rows.Last().Items.Single(i => i.ProductId == coffee.Id).UnitCostSnapshot);
    }

    [Fact]
    public async Task Checkout_takes_locks_in_the_fixed_order_and_commits_only_after_saving()
    {
        var w = new World();
        var result = await w.Handler.CheckoutCashAsync(w.Command("lock-1"));
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "begin", "key", "shift", "products", "commit", "rollback" }, w.Tx.Calls);
    }

    [Fact]
    public async Task Checkout_without_a_key_takes_no_key_lock_but_still_locks_shift_then_products()
    {
        var w = new World();
        Assert.True((await w.Handler.CheckoutCashAsync(w.Command(null))).IsSuccess);
        Assert.Equal(new[] { "begin", "shift", "products", "commit", "rollback" }, w.Tx.Calls);
    }

    [Fact]
    public async Task A_request_that_waited_for_the_key_gets_the_original_invoice_and_writes_nothing()
    {
        var w = new World();
        await w.Handler.CheckoutCashAsync(w.Command("lock-2"));
        w.Tx.Calls.Clear();
        var second = await w.Handler.CheckoutCashAsync(w.Command("lock-2"));
        Assert.True(second.IsSuccess);
        Assert.Equal(new[] { "begin", "key", "rollback" }, w.Tx.Calls); // no shift or product lock, no commit
        Assert.Single(w.Sales.Rows);
        Assert.Equal(1, w.Uow.Saves);
    }

    [Fact]
    public async Task Key_lock_timeout_writes_nothing_and_asks_for_the_same_key_again()
    {
        var w = new World();
        w.Tx.KeyResult = KeyLockResult.TimedOut;
        var result = await w.Handler.CheckoutCashAsync(w.Command("lock-3"));
        Assert.False(result.IsSuccess);
        Assert.Contains("same idempotency key", result.Error);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(0, w.Uow.Saves);
        Assert.DoesNotContain("commit", w.Tx.Calls);
        Assert.Equal(7m + 3m, w.Cola.StockQuantity);
    }

    [Fact]
    public async Task A_failure_after_the_number_was_taken_notes_the_gap_and_propagates()
    {
        var w = new World();
        w.Uow.OnSave = () => throw new InvalidOperationException("save failed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Handler.CheckoutCashAsync(w.Command("lock-5")));
        Assert.Contains(w.Rejections.Records, r => r.EntityId == "GS-2026-00001");
        Assert.DoesNotContain("commit", w.Tx.Calls);
    }

    [Fact]
    public async Task A_lost_commit_answer_never_marks_the_number_unused()
    {
        var w = new World();
        w.Tx.CommitError = new InvalidOperationException("connection lost during commit");
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.Handler.CheckoutCashAsync(w.Command("lock-6")));
        Assert.DoesNotContain(w.Rejections.Records, r => r.Action.Contains("Unused", StringComparison.OrdinalIgnoreCase) || r.EntityId == "GS-2026-00001");
    }

    [Fact]
    public async Task A_refused_checkout_never_commits_and_opens_no_transaction_at_all()
    {
        // Owner, 12 Dec 2026: work that has nothing to do with saving must not hold a transaction open. The discount
        // permission is read before the transaction opens, so a refusal now happens with no transaction at all - a
        // stronger promise than the rollback this test used to assert.
        var w = new World();
        var result = await w.Handler.CheckoutCashAsync(w.Command("lock-4", new DiscountRequest(DiscountType.Fixed, 1m, "x"), admin: false));
        Assert.False(result.IsSuccess);
        Assert.Equal("Only an Admin can apply a discount.", result.Error);
        Assert.Empty(w.Tx.Calls);
        Assert.DoesNotContain("commit", w.Tx.Calls);
    }

    [Fact]
    public async Task SameKeyTwice_ReturnsSameInvoice_ChargesAndDecrementsOnce()
    {
        var w = new World();

        var first = await w.Handler.CheckoutCashAsync(w.Command("k-1"));
        var second = await w.Handler.CheckoutCashAsync(w.Command("k-1"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
        Assert.Single(w.Sales.Rows);
        Assert.Equal(7m, w.Cola.StockQuantity);
        Assert.Equal(160m, w.Shifts.Shift.ExpectedCash);
        Assert.Equal(1, w.Uow.Saves);
        Assert.Single(w.Audit.Actions);
    }

    [Fact]
    public async Task SameKeyTwice_WithDiscount_AppliesDiscountOnce()
    {
        var w = new World();
        var discount = new DiscountRequest(DiscountType.Fixed, 6m, "regular customer");

        var first = await w.Handler.CheckoutCashAsync(w.Command("k-2", discount, admin: true));
        var second = await w.Handler.CheckoutCashAsync(w.Command("k-2", discount, admin: true));

        Assert.Equal(54m, first.Value!.Total);
        Assert.Equal(54m, second.Value!.Total);
        Assert.Equal(154m, w.Shifts.Shift.ExpectedCash);
        Assert.Single(w.Sales.Rows);
    }

    [Fact]
    public async Task TwoSeparatePurchases_WithIdenticalCart_AndDifferentKeys_BothGoThrough()
    {
        var w = new World();

        var first = await w.Handler.CheckoutCashAsync(w.Command("buy-1"));
        var second = await w.Handler.CheckoutCashAsync(w.Command("buy-2"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Value!.Id, second.Value!.Id);
        Assert.Equal(2, w.Sales.Rows.Count);
        Assert.Equal(4m, w.Cola.StockQuantity);
        Assert.Equal(220m, w.Shifts.Shift.ExpectedCash);
    }

    [Fact]
    public async Task SameKey_ForDifferentCartContent_IsRejected_AndChargesNothingExtra()
    {
        var w = new World();
        await w.Handler.CheckoutCashAsync(w.Command("k-9"));

        var different = new CheckoutCommand(w.Shifts.Shift.Id, Staff, false,
            new[] { new SaleLineInput(w.Cola.Id, 5) }, null, null, "k-9");
        var result = await w.Handler.CheckoutCashAsync(different);

        Assert.False(result.IsSuccess);
        Assert.Single(w.Sales.Rows);
        Assert.Equal(7m, w.Cola.StockQuantity);
    }

    [Fact]
    public async Task KeyUsedByAnotherStaff_IsRejected_NotReplayed()
    {
        var w = new World();
        await w.Handler.CheckoutCashAsync(w.Command("k-3"));

        var other = new CheckoutCommand(w.Shifts.Shift.Id, Guid.NewGuid(), false,
            new[] { new SaleLineInput(w.Cola.Id, 1) }, null, null, "k-3");
        var result = await w.Handler.CheckoutCashAsync(other);

        Assert.False(result.IsSuccess);
        Assert.Single(w.Sales.Rows);
    }

    [Fact]
    public async Task ConcurrentDuplicate_LosingRequest_GetsTheWinnersInvoice()
    {
        // Simulates two identical requests in flight: the winner commits between our key check and our save,
        // so our save hits the unique index on the idempotency key.
        var w = new World();
        var winner = Sale.CheckoutCash(w.Shifts.Shift, Staff, "GS-WINNER",
            new[] { new Sale.ProductLine(w.Cola, 3) }, null, null, "k-4");
        w.Uow.OnSave = () =>
        {
            w.Sales.Rows.Remove(w.Sales.Rows.Last());
            w.Sales.Rows.Add(winner);
            throw new PersistenceConflictException("unique");
        };

        var result = await w.Handler.CheckoutCashAsync(w.Command("k-4"));

        Assert.True(result.IsSuccess);
        Assert.Equal(winner.Id, result.Value!.Id);
    }

    [Fact]
    public async Task ConcurrentConflictWithoutWinner_ReportsRetryMessage()
    {
        var w = new World();
        w.Uow.OnSave = () =>
        {
            w.Sales.Rows.Remove(w.Sales.Rows.Last()); // the failed insert never reaches the database
            throw new PersistenceConflictException("stock changed");
        };

        var result = await w.Handler.CheckoutCashAsync(w.Command("k-5"));

        Assert.False(result.IsSuccess);
        Assert.Contains("try again", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SecondRefund_IsRejected_NoSecondCashOutOrStockReturn()
    {
        var w = new World();
        var sale = (await w.Handler.CheckoutCashAsync(w.Command("k-6"))).Value!;

        var first = await w.Handler.RefundAsync(sale.Id, Admin, "customer returned", true, null);
        var second = await w.Handler.RefundAsync(sale.Id, Admin, "again", true, null);

        Assert.True(first.IsSuccess);
        Assert.False(second.IsSuccess);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash); // 100 + 60 sale - 60 refund, once
    }

    [Fact]
    public async Task Refund_posts_to_the_shift_open_now_whoever_owns_it_with_the_admin_as_approver()
    {
        var w = new World();
        var sale = (await w.Handler.CheckoutCashAsync(w.Command("k-7"))).Value!;
        var result = await w.Handler.RefundAsync(sale.Id, Admin, "returned", false, null);
        Assert.True(result.IsSuccess);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash); // the staff shift is the one open: 160 - 60
        Assert.Equal(Admin, Assert.Single((await w.Sales.GetAsync(sale.Id))!.Refunds).ApprovedById);
    }

    [Fact]
    public async Task Refund_with_someone_elses_shift_id_is_rejected_and_changes_nothing()
    {
        var w = new World();
        var sale = (await w.Handler.CheckoutCashAsync(w.Command("k-8"))).Value!;
        var result = await w.Handler.RefundAsync(sale.Id, Admin, "returned", true, Guid.NewGuid()); // not the open shift
        Assert.False(result.IsSuccess);
        Assert.Contains("not allowed", result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(7m, w.Cola.StockQuantity);
        Assert.Equal(160m, w.Shifts.Shift.ExpectedCash);
        Assert.Contains("Sale.RefundRejected", w.Rejections.Actions);
    }

    [Fact]
    public async Task Refund_with_no_open_shift_is_blocked_before_any_change()
    {
        var w = new World();
        var sale = (await w.Handler.CheckoutCashAsync(w.Command("k-9"))).Value!;
        w.Shifts.Shift.Close(w.Shifts.Shift.ExpectedCash, null);
        var result = await w.Handler.RefundAsync(sale.Id, Admin, "returned", true, null);
        Assert.False(result.IsSuccess);
        Assert.Equal(7m, w.Cola.StockQuantity);
        Assert.Equal(160m, w.Shifts.Shift.ExpectedCash);
    }

    [Fact]
    public async Task Refund_without_restock_leaves_stock_alone_and_with_explicit_restock_returns_it()
    {
        var a = new World();
        var saleA = (await a.Handler.CheckoutCashAsync(a.Command("k-11"))).Value!;
        Assert.True((await a.Handler.RefundAsync(saleA.Id, Admin, "damaged goods", false, null)).IsSuccess);
        Assert.Equal(7m, a.Cola.StockQuantity);

        var b = new World();
        var saleB = (await b.Handler.CheckoutCashAsync(b.Command("k-12"))).Value!;
        Assert.True((await b.Handler.RefundAsync(saleB.Id, Admin, "checked and resalable", true, null)).IsSuccess);
        Assert.Equal(10m, b.Cola.StockQuantity);
    }

    [Fact]
    public async Task Refund_is_rejected_when_more_than_one_shift_is_open_and_nothing_changes()
    {
        var w = new World();
        var sale = (await w.Handler.CheckoutCashAsync(w.Command("k-13"))).Value!;
        w.Shifts.ExtraAdminShifts.Add(new BusinessDay(new DateOnly(2026, 11, 22)).OpenShift(Admin, 50m));

        var result = await w.Handler.RefundAsync(sale.Id, Admin, "returned", true, null);

        Assert.False(result.IsSuccess);
        Assert.Contains("more than one shift is open", result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(7m, w.Cola.StockQuantity);
        Assert.Equal(160m, w.Shifts.Shift.ExpectedCash);
        Assert.Equal(50m, w.Shifts.ExtraAdminShifts[0].ExpectedCash);
        Assert.Contains("Sale.RefundRejected", w.Rejections.Actions);
    }

    [Fact]
    public async Task SameKey_SameDiscount_DifferentReason_IsRejected_AndChargesNothingExtra()
    {
        var w = new World();
        var first = await w.Handler.CheckoutCashAsync(w.Command("k-b10", new DiscountRequest(DiscountType.Fixed, 6m, "regular customer"), admin: true));
        Assert.True(first.IsSuccess, first.Error);

        var second = await w.Handler.CheckoutCashAsync(w.Command("k-b10", new DiscountRequest(DiscountType.Fixed, 6m, "owner friend"), admin: true));

        Assert.False(second.IsSuccess);
        Assert.Single(w.Sales.Rows);
        Assert.Equal(7m, w.Cola.StockQuantity);
    }

    [Fact]
    public async Task SameKey_SameDiscount_ReasonWithOnlyOuterSpaces_IsTheSameRequest()
    {
        var w = new World();
        var first = await w.Handler.CheckoutCashAsync(w.Command("k-b10b", new DiscountRequest(DiscountType.Fixed, 6m, "regular customer"), admin: true));
        var again = await w.Handler.CheckoutCashAsync(w.Command("k-b10b", new DiscountRequest(DiscountType.Fixed, 6m, "  regular customer "), admin: true));

        Assert.True(again.IsSuccess, again.Error);
        Assert.Equal(first.Value!.Id, again.Value!.Id);
        Assert.Single(w.Sales.Rows);
    }

    private sealed class FixedSettings(params (string Key, string Value)[] rows) : ISettingsRepository
    {
        public Task<IReadOnlyList<SystemSetting>> ListAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SystemSetting>>(rows.Select(r => new SystemSetting(r.Key, r.Value, Admin, DateTimeOffset.UtcNow)).ToList());
        public Task<SystemSetting?> GetAsync(string key, CancellationToken ct = default)
            => Task.FromResult(rows.Where(r => r.Key == key).Select(r => new SystemSetting(r.Key, r.Value, Admin, DateTimeOffset.UtcNow)).FirstOrDefault());
        public Task AddAsync(SystemSetting setting, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static SaleHandler HandlerWith(World w, ISettingsRepository settings)
        => new(w.Sales, w.Products, w.Shifts, new NoSessions(), w.Uow, w.Audit, StockGates.Open, w.Rejections, settings);

    [Fact]
    public async Task AdminDiscount_AboveTheStoredCap_IsRefused_AndNothingChanges()
    {
        var w = new World();
        // No stored settings: the defaults apply (10% on products).
        var handler = HandlerWith(w, new FixedSettings());

        // Subtotal 60. 20% = 12 is above the 10% cap.
        var tooMuch = await handler.CheckoutCashAsync(w.Command("k-cap1", new DiscountRequest(DiscountType.Percent, 20m, "promo"), admin: true));
        var fine = await handler.CheckoutCashAsync(w.Command("k-cap2", new DiscountRequest(DiscountType.Percent, 10m, "promo"), admin: true));

        Assert.False(tooMuch.IsSuccess);
        Assert.Contains("above the maximum allowed", tooMuch.Error!);
        Assert.True(fine.IsSuccess, fine.Error);
        Assert.Single(w.Sales.Rows);
        Assert.Equal(7m, w.Cola.StockQuantity);
    }

    [Fact]
    public async Task HundredPercentDiscount_IsRefusedUnlessZeroTotalIsAllowedInSettings()
    {
        var w = new World();
        var caps = new (string, string)[]
        {
            (GHOST.Application.Settings.SettingsCatalog.MaxProductDiscountPercent, "100"),
            (GHOST.Application.Settings.SettingsCatalog.MaxGamingDiscountPercent, "100"),
        };
        var refused = await HandlerWith(w, new FixedSettings(caps)).CheckoutCashAsync(w.Command("k-zero1", new DiscountRequest(DiscountType.Percent, 100m, "gift"), admin: true));
        Assert.False(refused.IsSuccess);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(10m, w.Cola.StockQuantity);

        var handler = HandlerWith(w, new FixedSettings(caps.Append((GHOST.Application.Settings.SettingsCatalog.AllowZeroTotalInvoice, "1")).ToArray()));
        var allowed = await handler.CheckoutCashAsync(w.Command("k-zero2", new DiscountRequest(DiscountType.Percent, 100m, "gift"), admin: true));
        Assert.True(allowed.IsSuccess, allowed.Error);
        Assert.Equal(0m, allowed.Value!.Total);
    }

    // ---- invoice number: gaps are allowed, duplicates and silent gaps are not ----

    [Fact]
    public async Task FailedCheckout_AfterTakingANumber_RecordsThatNumberAsUnused_WithTheReason()
    {
        var w = new World();
        var tooMany = new CheckoutCommand(w.Shifts.Shift.Id, Staff, false,
            new[] { new SaleLineInput(w.Cola.Id, 50) }, null, null, "fail-1");

        var result = await w.Handler.CheckoutCashAsync(tooMany);

        Assert.False(result.IsSuccess);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(1, w.Sales.Counter); // one number was taken and is not given back
        var note = Assert.Single(w.Rejections.Records, r => r.Action == InvoiceNumberGaps.UnusedNumberAction);
        Assert.Equal("GS-2026-00001", note.EntityId);
        Assert.False(string.IsNullOrWhiteSpace(note.Reason));
    }

    [Fact]
    public async Task NextSale_AfterAFailedOne_GetsANewNumber_NeverTheFailedOne()
    {
        var w = new World();
        var tooMany = new CheckoutCommand(w.Shifts.Shift.Id, Staff, false,
            new[] { new SaleLineInput(w.Cola.Id, 50) }, null, null, "fail-2");
        await w.Handler.CheckoutCashAsync(tooMany);

        var ok = await w.Handler.CheckoutCashAsync(w.Command("ok-2"));

        Assert.True(ok.IsSuccess);
        Assert.Equal("GS-2026-00002", ok.Value!.InvoiceNumber);
    }

    [Fact]
    public async Task RetryWithSameKey_AfterSuccess_TakesNoNewNumber_AndRecordsNoUnusedNote()
    {
        var w = new World();

        await w.Handler.CheckoutCashAsync(w.Command("retry-1"));
        await w.Handler.CheckoutCashAsync(w.Command("retry-1"));
        await w.Handler.CheckoutCashAsync(w.Command("retry-1"));

        Assert.Equal(1, w.Sales.Counter);
        Assert.Single(w.Sales.Rows);
        Assert.DoesNotContain(w.Rejections.Records, r => r.Action == InvoiceNumberGaps.UnusedNumberAction);
    }

    [Fact]
    public async Task ConcurrentDuplicate_Loser_RecordsItsNumberAsUnused_AndTheWinnerKeepsItsOwn()
    {
        var w = new World();
        var winner = Sale.CheckoutCash(w.Shifts.Shift, Staff, "GS-2026-00099",
            new[] { new Sale.ProductLine(w.Cola, 3) }, null, null, "dup-1");
        w.Uow.OnSave = () =>
        {
            w.Sales.Rows.Remove(w.Sales.Rows.Last());
            w.Sales.Rows.Add(winner);
            throw new PersistenceConflictException("unique");
        };

        var result = await w.Handler.CheckoutCashAsync(w.Command("dup-1"));

        Assert.True(result.IsSuccess);
        Assert.Equal("GS-2026-00099", result.Value!.InvoiceNumber);
        var note = Assert.Single(w.Rejections.Records, r => r.Action == InvoiceNumberGaps.UnusedNumberAction);
        Assert.Equal("GS-2026-00001", note.EntityId); // the loser's own number, not the winner's
        Assert.Contains("same idempotency key", note.Reason);
    }

    [Fact]
    public async Task ConflictWithoutWinner_RecordsTheUnusedNumber()
    {
        var w = new World();
        w.Uow.OnSave = () =>
        {
            w.Sales.Rows.Remove(w.Sales.Rows.Last());
            throw new PersistenceConflictException("stock changed");
        };

        var result = await w.Handler.CheckoutCashAsync(w.Command("conf-1"));

        Assert.False(result.IsSuccess);
        Assert.Single(w.Rejections.Records, r => r.Action == InvoiceNumberGaps.UnusedNumberAction && r.EntityId == "GS-2026-00001");
    }

    [Fact]
    public async Task RejectionBeforeANumberIsTaken_ConsumesNoNumber()
    {
        var w = new World();
        var unknownProduct = new CheckoutCommand(w.Shifts.Shift.Id, Staff, false,
            new[] { new SaleLineInput(Guid.NewGuid(), 1) }, null, null, "none-1");

        var result = await w.Handler.CheckoutCashAsync(unknownProduct);

        Assert.False(result.IsSuccess);
        Assert.Equal(0, w.Sales.Counter);
        Assert.DoesNotContain(w.Rejections.Records, r => r.Action == InvoiceNumberGaps.UnusedNumberAction);
    }
}

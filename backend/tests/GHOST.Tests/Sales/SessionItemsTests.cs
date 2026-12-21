using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sales;
using GHOST.Application.Sessions;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sales;

/// <summary>Proof: products added to a session land on its invoice exactly once, with server prices and stock.</summary>
public sealed class SessionItemsTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Items : ISessionItemRepository
    {
        public List<SessionItem> Rows = new();
        public Task AddAsync(SessionItem item, CancellationToken ct = default) { Rows.Add(item); return Task.CompletedTask; }
        public Task<SessionItem?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(i => i.Id == id));
        public Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => i.SessionId == sessionId && !i.IsRemoved).ToList());
        public Task<IReadOnlyList<SessionItem>> ListUnchargedFromCancelledAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => !i.IsRemoved).ToList());
        public Task<IReadOnlyList<SessionItem>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => ids.Contains(i.Id)).ToList());
    }

    private sealed class Sessions : ISessionRepository
    {
        public Session? One;
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(One is not null && One.Id == id ? One : null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Device?>(null);
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session session, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SaleRepo : ISaleRepository
    {
        public List<Sale> Rows = new();
        public int Counter;
        public Task<Sale?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(s => s.Id == id));
        public Task<Sale?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(s => s.IdempotencyKey == key));
        public Task<bool> SessionIsInvoicedAsync(Guid sessionId, CancellationToken ct = default) => Task.FromResult(Rows.Any(s => s.SessionId == sessionId));
        public Task<string> NextInvoiceNumberAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult($"GS-2026-{++Counter:D5}");
        public Task<IReadOnlyList<Sale>> ListAsync(Guid? shiftId, SaleStatus? status, Guid? createdById, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Sale>>(Rows);
        public Task AddAsync(Sale sale, CancellationToken ct = default) { Rows.Add(sale); return Task.CompletedTask; }
    }

    private sealed class Products : IProductRepository
    {
        public Dictionary<Guid, Product> Map = new();
        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(ids.Where(Map.ContainsKey).Select(i => Map[i]).ToList());
        public Task<Product?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Map.GetValueOrDefault(id));
        public Task<Product?> GetByBarcodeAsync(string barcode, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string barcode, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(ProductStatus? status, string? search, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(Map.Values.ToList());
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, int take, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StockMovement>>(new List<StockMovement>());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product product, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class OneShift : IShiftRepository
    {
        public Shift Shift = null!;
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(new List<Shift> { Shift });
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(new List<Shift>());
        public Task<Shift?> GetWithCashAsync(Guid shiftId, CancellationToken ct = default) => Task.FromResult<Shift?>(Shift);
        public Task<Shift?> GetAsync(Guid shiftId, CancellationToken ct = default) => Task.FromResult<Shift?>(Shift);
        public Task<bool> HandoverExistsAsync(Guid f, Guid t, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Audit : IAuditTrail
    {
        public List<string> Actions = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) => Actions.Add(action);
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private sealed class World
    {
        public Items Items = new(); public Sessions Sessions = new(); public SaleRepo Sales = new(); public Products Products = new(); public OneShift Shifts = new(); public Audit Audit = new();
        public Product Cola; public Product Chips; public Session Session; public SessionItemsHandler ItemsHandler; public SaleHandler Sale; public CarriedDrinksHandler Carried;

        public World()
        {
            var day = new BusinessDay(new DateOnly(2026, 11, 29));
            Shifts.Shift = day.OpenShift(Staff, 100m);
            Cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);
            Cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 12m);
            Products.Map[Cola.Id] = Cola;
            Session = new Session(Shifts.Shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
            Sessions.One = Session;
            ItemsHandler = new SessionItemsHandler(Sessions, Items, Products, Sales, new Uow(), Audit);
            Chips = Product.CreateActive("Chips", null, null, "Snacks", "bag", 10m, Admin);
            Chips.ApplyMovement(StockMovementType.Purchase, 5, Admin, "seed", unitCost: 6m);
            Products.Map[Chips.Id] = Chips;
            Sale = new SaleHandler(Sales, Products, Shifts, Sessions, new Uow(), Audit, StockGates.Open, null, null, Items);
            Carried = new CarriedDrinksHandler(Items, Sessions, Products);
        }

        public CheckoutCommand Checkout(string key, params SaleLineInput[] extra) => new(Shifts.Shift.Id, Staff, false, extra, Session.Id, null, key);

        /// <summary>A drinks-only sale: no session, the same shape the till uses for the drinks a cancelled session kept.</summary>
        public CheckoutCommand DrinksOnly(string key, IReadOnlyList<Guid>? carried, params SaleLineInput[] lines)
            => new(Shifts.Shift.Id, Staff, false, lines, null, null, key, CarriedItemIds: carried);
    }

    [Fact]
    public async Task ItemsAddedToSession_LandOnItsInvoiceOnce_AndStockMovesOnce()
    {
        var w = new World();
        Assert.True((await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 2, Staff)).IsSuccess);
        Assert.True((await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 1, Staff)).IsSuccess);
        w.Session.CompleteSession(w.Shifts.Shift.Id);

        var first = await w.Sale.CheckoutCashAsync(w.Checkout("k-1"));
        var again = await w.Sale.CheckoutCashAsync(w.Checkout("k-1"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(first.Value!.Id, again.Value!.Id);
        var cola = first.Value.Items.Single(i => i.ItemType != "GamingSession" && i.Description == "Cola");
        Assert.Equal(3m, cola.Quantity);
        Assert.Equal(60m, cola.LineTotal);
        Assert.Equal(7m, w.Cola.StockQuantity);
        Assert.Single(w.Sales.Rows);
    }

    [Fact]
    public async Task SecondInvoiceForSameSession_IsRefused_SoItemsCannotRepeat()
    {
        var w = new World();
        await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 1, Staff);
        w.Session.CompleteSession(w.Shifts.Shift.Id);
        Assert.True((await w.Sale.CheckoutCashAsync(w.Checkout("a"))).IsSuccess);
        var second = await w.Sale.CheckoutCashAsync(w.Checkout("b"));
        Assert.False(second.IsSuccess);
        Assert.Equal(9m, w.Cola.StockQuantity);
    }

    [Fact]
    public async Task RemovedItem_IsNotBilled_AndAfterInvoiceItemsAreLocked()
    {
        var w = new World();
        var added = await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 2, Staff);
        Assert.True((await w.ItemsHandler.RemoveAsync(w.Session.Id, added.Value!.Id, Staff)).IsSuccess);
        w.Session.CompleteSession(w.Shifts.Shift.Id);
        var sale = await w.Sale.CheckoutCashAsync(w.Checkout("k"));
        Assert.DoesNotContain(sale.Value!.Items, i => i.Description == "Cola");
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.False((await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 1, Staff)).IsSuccess);
    }

    [Fact]
    public async Task Add_RejectsMoreThanStock_AndCountsEarlierItems()
    {
        var w = new World();
        Assert.True((await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 8, Staff)).IsSuccess);
        Assert.False((await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 3, Staff)).IsSuccess);
        Assert.False((await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 0, Staff)).IsSuccess);
    }

    [Fact]
    public async Task CancelledSession_KeepsItsDrinks_AndTheyAreChargedWithoutASession()
    {
        var w = new World();
        var added = await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 2, Staff);
        Assert.True(added.IsSuccess, added.Error);

        w.Session.CancelSession(w.Shifts.Shift.Id, "customer left");
        Assert.Equal(SessionStatus.Cancelled, w.Session.Status);

        // The drinks are still there, unpriced and out of nobody's stock yet.
        var carried = await w.Carried.ListAsync();
        Assert.True(carried.IsSuccess, carried.Error);
        var row = Assert.Single(carried.Value!);
        Assert.Equal(w.Cola.Id, row.ProductId);
        Assert.Equal(2m, row.Quantity);
        Assert.Equal(40m, row.LineTotal);
        Assert.Equal(10m, w.Cola.StockQuantity);

        // Charged on the drinks-only page: no session, the same two colas, and only now does stock move.
        var sale = await w.Sale.CheckoutCashAsync(w.DrinksOnly("k-carried", new[] { row.ItemId }, new SaleLineInput(w.Cola.Id, 2)));
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Null(sale.Value!.SessionId);
        Assert.Equal(40m, sale.Value.Total);
        Assert.Equal(8m, w.Cola.StockQuantity);

        // Once charged it is off the list, so it cannot be charged a second time.
        var after = await w.Carried.ListAsync();
        Assert.Empty(after.Value!);
    }

    [Fact]
    public async Task CarriedDrink_IsRefusedWhenTheInvoiceDoesNotCarryIt()
    {
        var w = new World();
        var added = await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 2, Staff);
        w.Session.CancelSession(w.Shifts.Shift.Id, "customer left");

        var sale = await w.Sale.CheckoutCashAsync(w.DrinksOnly("k-short", new[] { added.Value!.Id }, new SaleLineInput(w.Chips.Id, 1)));

        Assert.False(sale.IsSuccess);
        Assert.Contains("does not carry every drink", sale.Error);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Single((await w.Carried.ListAsync()).Value!);
    }

    [Fact]
    public async Task CarriedDrink_CannotBeChargedTwice()
    {
        var w = new World();
        var added = await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 1, Staff);
        w.Session.CancelSession(w.Shifts.Shift.Id, "customer left");

        var first = await w.Sale.CheckoutCashAsync(w.DrinksOnly("k-1", new[] { added.Value!.Id }, new SaleLineInput(w.Cola.Id, 1)));
        Assert.True(first.IsSuccess, first.Error);

        var second = await w.Sale.CheckoutCashAsync(w.DrinksOnly("k-2", new[] { added.Value!.Id }, new SaleLineInput(w.Cola.Id, 1)));
        Assert.False(second.IsSuccess);
        Assert.Contains("already charged", second.Error);
        Assert.Equal(9m, w.Cola.StockQuantity);
    }

    [Fact]
    public async Task RunningSession_DrinksAreNotCarried_AndAnUnknownItemIsRefused()
    {
        var w = new World();
        await w.ItemsHandler.AddAsync(w.Session.Id, w.Cola.Id, 1, Staff);
        Assert.Empty((await w.Carried.ListAsync()).Value!);

        var sale = await w.Sale.CheckoutCashAsync(w.DrinksOnly("k-x", new[] { Guid.NewGuid() }, new SaleLineInput(w.Cola.Id, 1)));
        Assert.False(sale.IsSuccess);
        Assert.Contains("was not found", sale.Error);
    }
}

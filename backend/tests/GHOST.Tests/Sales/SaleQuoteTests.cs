using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sales;

/// <summary>
/// F2 proof: the server quote and the real checkout price the same basket the same way,
/// and a quote never writes anything (no invoice, no stock, no cash, no audit row).
/// </summary>
public sealed class SaleQuoteTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Sales : ISaleRepository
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

    private sealed class Sessions : ISessionRepository
    {
        public Session? One;
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(One is not null && One.Id == id ? One : null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Device?>(null);
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session session, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Items : ISessionItemRepository
    {
        public List<SessionItem> Rows = new();
        public Task AddAsync(SessionItem item, CancellationToken ct = default) { Rows.Add(item); return Task.CompletedTask; }
        public Task<SessionItem?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.FirstOrDefault(i => i.Id == id));
        public Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => i.SessionId == sessionId && !i.IsRemoved).ToList());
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
        public Sales Sales = new(); public Products Products = new(); public OneShift Shifts = new();
        public Sessions Sessions = new(); public Items Items = new(); public Audit Audit = new();
        public SaleHandler Handler;
        public Product Cola;

        public World()
        {
            var day = new BusinessDay(new DateOnly(2026, 11, 30));
            Shifts.Shift = day.OpenShift(Staff, 100m);
            Cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);
            Cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 12m);
            Products.Map[Cola.Id] = Cola;
            Handler = new SaleHandler(Sales, Products, Shifts, Sessions, new Uow(), Audit, null, null, Items);
        }

        public QuoteCommand Quote(bool admin = false, DiscountRequest? discount = null, Guid? sessionId = null, params SaleLineInput[] lines)
            => new(Shifts.Shift.Id, admin ? Admin : Staff, admin, lines, sessionId, discount);

        public CheckoutCommand Checkout(bool admin = false, DiscountRequest? discount = null, Guid? sessionId = null, params SaleLineInput[] lines)
            => new(Shifts.Shift.Id, admin ? Admin : Staff, admin, lines, sessionId, discount, "q-" + Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public async Task Quote_prices_like_checkout_and_writes_nothing()
    {
        var w = new World();

        var quote = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(w.Cola.Id, 3)));

        Assert.True(quote.IsSuccess, quote.Error);
        Assert.Equal(60m, quote.Value!.Subtotal);
        Assert.Equal(0m, quote.Value.DiscountAmount);
        Assert.Equal(60m, quote.Value.Total);
        Assert.Equal(60m, quote.Value.Lines.Single().LineTotal);
        Assert.Empty(quote.Value.Warnings);

        // Nothing happened: no invoice, no stock moved, no cash, no audit, no invoice number taken.
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(0, w.Sales.Counter);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash);
        Assert.Empty(w.Audit.Actions);

        // And the real checkout of the same basket charges exactly the quoted total.
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(lines: new SaleLineInput(w.Cola.Id, 3)));
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(quote.Value.Total, sale.Value!.Total);
    }

    [Fact]
    public async Task Quote_applies_the_special_price_only_when_asked_and_only_to_listed_products()
    {
        var w = new World();
        w.Cola.SetSpecialPrice(15m);
        var plain = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(w.Cola.Id, 3)));
        var special = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(w.Cola.Id, 3)) with { SpecialPrice = true });

        Assert.Equal(60m, plain.Value!.Total);
        Assert.Equal(45m, special.Value!.Total);
        Assert.Equal(15m, special.Value.Lines.Single().UnitPrice);

        var other = Product.CreateActive("Chips", null, null, "Snacks", "bag", 10m, Admin);
        other.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 5m);
        w.Products.Map[other.Id] = other;
        var mixed = await w.Handler.QuoteAsync(w.Quote(lines: new[] { new SaleLineInput(w.Cola.Id, 1), new SaleLineInput(other.Id, 2) }) with { SpecialPrice = true });
        Assert.Equal(35m, mixed.Value!.Total);
    }

    [Fact]
    public async Task Short_payment_through_the_handler_needs_the_debt_choice_and_the_choice_is_part_of_the_key_fingerprint()
    {
        var w = new World();
        var line = new SaleLineInput(w.Cola.Id, 2); // 40
        var key = "short-" + Guid.NewGuid().ToString("N");
        CheckoutCommand Cmd(bool debt) => w.Checkout(lines: line) with { IdempotencyKey = key, AmountReceived = 30m, CustomerName = "أحمد", AllowDebt = debt };

        var refused = await w.Handler.CheckoutCashAsync(Cmd(false));
        Assert.False(refused.IsSuccess);
        Assert.Contains("Remaining: 10", refused.Error);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash);

        var ok = await w.Handler.CheckoutCashAsync(Cmd(true));
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(10m, ok.Value!.DebtAmount);

        // Replay with the same choice returns the same invoice; the same key without the choice is a different request.
        var replay = await w.Handler.CheckoutCashAsync(Cmd(true));
        Assert.True(replay.IsSuccess);
        Assert.Single(w.Sales.Rows);
        var different = await w.Handler.CheckoutCashAsync(Cmd(false));
        Assert.False(different.IsSuccess);
        Assert.Single(w.Sales.Rows);
    }

    [Fact]
    public async Task Quote_includes_the_gaming_charge_and_items_added_to_the_session()
    {
        var w = new World();
        var session = new Session(w.Shifts.Shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        w.Sessions.One = session;
        w.Items.Rows.Add(new SessionItem(session.Id, w.Cola.Id, 2, Staff));
        session.CompleteSession(w.Shifts.Shift.Id);

        var quote = await w.Handler.QuoteAsync(w.Quote(sessionId: session.Id, lines: new SaleLineInput(w.Cola.Id, 1)));

        Assert.True(quote.IsSuccess, quote.Error);
        var gaming = session.GetTotalAmount();
        Assert.Equal(gaming, quote.Value!.GamingAmount);
        // The 2 cans added during the session merge with the 1 in the cart: one line of 3.
        var cola = quote.Value.Lines.Single();
        Assert.Equal(3m, cola.Quantity);
        Assert.Equal(60m + gaming, quote.Value.Total);

        // Checkout of the same content charges the same grand total.
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(sessionId: session.Id, lines: new SaleLineInput(w.Cola.Id, 1)));
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(quote.Value.Total, sale.Value!.Total);
    }

    [Fact]
    public async Task Quote_and_checkout_apply_the_same_discount()
    {
        var w = new World();
        var discount = new DiscountRequest(DiscountType.Percent, 10m, "regular customer");

        var quote = await w.Handler.QuoteAsync(w.Quote(admin: true, discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(admin: true, discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));

        Assert.True(quote.IsSuccess, quote.Error);
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(sale.Value!.DiscountAmount, quote.Value!.DiscountAmount);
        Assert.Equal(6m, quote.Value.DiscountAmount); // floor(60 x 10%)
        Assert.Equal(sale.Value.Total, quote.Value.Total);
    }

    [Fact]
    public async Task Quote_and_checkout_reject_an_over_cap_discount_with_the_same_message()
    {
        var w = new World();
        // 50% on a products-only basket exceeds the default 10% product cap.
        var discount = new DiscountRequest(DiscountType.Percent, 50m, "too much");

        var quote = await w.Handler.QuoteAsync(w.Quote(admin: true, discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(admin: true, discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));

        Assert.False(quote.IsSuccess);
        Assert.False(sale.IsSuccess);
        Assert.Equal(sale.Error, quote.Error);
    }

    [Fact]
    public async Task Quote_warns_when_stock_is_short_but_checkout_is_the_guard()
    {
        var w = new World();

        var quote = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(w.Cola.Id, 11)));

        Assert.True(quote.IsSuccess, quote.Error);
        Assert.Single(quote.Value!.Warnings);
        Assert.False(quote.Value.Lines.Single().StockSufficient);
        Assert.Equal(10m, quote.Value.Lines.Single().StockAvailable);

        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(lines: new SaleLineInput(w.Cola.Id, 11)));
        Assert.False(sale.IsSuccess);
    }

    [Fact]
    public async Task Quote_refuses_what_checkout_refuses()
    {
        var w = new World();

        // Staff may not discount.
        var staffDiscount = await w.Handler.QuoteAsync(w.Quote(discount: new DiscountRequest(DiscountType.Fixed, 5m, "no"), lines: new SaleLineInput(w.Cola.Id, 1)));
        Assert.False(staffDiscount.IsSuccess);
        Assert.Equal("Only an Admin can apply a discount.", staffDiscount.Error);

        // An empty basket.
        var empty = await w.Handler.QuoteAsync(w.Quote());
        Assert.False(empty.IsSuccess);

        // A fractional grand total breaks the whole-pound rule, exactly like checkout
        // (prices are whole pounds, but a fractional quantity can still produce a fraction).
        var fractional = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(w.Cola.Id, 0.51m)));
        Assert.False(fractional.IsSuccess);
        Assert.Contains("whole number of EGP", fractional.Error);

        // A product that is not for sale.
        var pending = Product.CreatePendingPricing("Chips", null, "Snacks", "bag", Staff);
        w.Products.Map[pending.Id] = pending;
        var notSellable = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(pending.Id, 1)));
        Assert.False(notSellable.IsSuccess);

        // An unknown product.
        var missing = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(Guid.NewGuid(), 1)));
        Assert.False(missing.IsSuccess);

        // Still nothing written anywhere.
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Empty(w.Audit.Actions);
    }
}

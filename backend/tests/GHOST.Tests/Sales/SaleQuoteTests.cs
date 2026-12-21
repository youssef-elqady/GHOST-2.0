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
        public Task<IReadOnlyList<SessionItem>> ListUnchargedFromCancelledAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => !i.IsRemoved).ToList());
        public Task<IReadOnlyList<SessionItem>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(Rows.Where(i => ids.Contains(i.Id)).ToList());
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

    /// <summary>Stored settings rows only; anything absent falls back to the catalog default.</summary>
    private sealed class Settings(params (string Key, string Value)[] rows) : ISettingsRepository
    {
        public Task<IReadOnlyList<SystemSetting>> ListAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SystemSetting>>(rows.Select(r => new SystemSetting(r.Key, r.Value, Admin, DateTimeOffset.UtcNow)).ToList());
        public Task<SystemSetting?> GetAsync(string key, CancellationToken ct = default)
            => Task.FromResult(rows.Where(r => r.Key == key).Select(r => new SystemSetting(r.Key, r.Value, Admin, DateTimeOffset.UtcNow)).FirstOrDefault());
        public Task AddAsync(SystemSetting setting, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class World
    {
        public Sales Sales = new(); public Products Products = new(); public OneShift Shifts = new();
        public Sessions Sessions = new(); public Items Items = new(); public Audit Audit = new();
        public SaleHandler Handler;
        public Product Cola;

        public World(ISettingsRepository? settings = null)
        {
            var day = new BusinessDay(new DateOnly(2026, 11, 30));
            Shifts.Shift = day.OpenShift(Staff, 100m);
            Cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);
            Cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 12m);
            Products.Map[Cola.Id] = Cola;
            Handler = new SaleHandler(Sales, Products, Shifts, Sessions, new Uow(), Audit, StockGates.Open, null, settings, Items);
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
    public async Task Quote_never_prices_a_stale_special_price_above_the_shelf_price()
    {
        // The special price (15) was set while the drink cost 20; a later offer cut the shelf price to 12. The cashier
        // ticks the special box and the quote must show the shelf price, not the stale special price.
        var w = new World();
        w.Cola.SetSpecialPrice(15m);
        w.Cola.SetSalePrice(12m, Admin, "عرض");

        var special = await w.Handler.QuoteAsync(w.Quote(lines: new SaleLineInput(w.Cola.Id, 3)) with { SpecialPrice = true });

        Assert.True(special.IsSuccess, special.Error);
        Assert.Equal(12m, special.Value!.Lines.Single().UnitPrice);
        Assert.Equal(36m, special.Value.Total);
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
    public async Task Quote_previews_a_running_session_but_checkout_still_refuses_it()
    {
        var w = new World();
        var session = new Session(w.Shifts.Shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        w.Sessions.One = session; // still Active: the customer has not left the device yet

        var quote = await w.Handler.QuoteAsync(w.Quote(sessionId: session.Id, lines: new SaleLineInput(w.Cola.Id, 1)));

        Assert.True(quote.IsSuccess, quote.Error);
        Assert.NotNull(quote.Value!.GamingAmount);
        Assert.Equal(20m + quote.Value.GamingAmount!.Value, quote.Value.Total);
        Assert.Contains(quote.Value.Warnings, x => x.Contains("still running"));

        // Preview only: nothing written, no stock or drawer moved, no invoice number taken.
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(0, w.Sales.Counter);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash);

        // The money rule is untouched: checkout still refuses a session that is not closed.
        var refused = await w.Handler.CheckoutCashAsync(w.Checkout(sessionId: session.Id, lines: new SaleLineInput(w.Cola.Id, 1)));
        Assert.False(refused.IsSuccess);
        Assert.Equal("Only a completed session can be invoiced.", refused.Error);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(10m, w.Cola.StockQuantity);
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

    // ---- Staff discount behind the Admin toggle (Sales:AllowStaffDiscount, OFF by default) ----

    [Fact]
    public async Task Staff_discount_is_refused_by_default_because_no_admin_enabled_it()
    {
        var w = new World();
        var discount = new DiscountRequest(DiscountType.Percent, 10m, "goodwill");

        var quote = await w.Handler.QuoteAsync(w.Quote(discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));

        Assert.False(quote.IsSuccess);
        Assert.Equal("Only an Admin can apply a discount.", quote.Error);
        Assert.False(sale.IsSuccess);
        Assert.Equal("Only an Admin can apply a discount.", sale.Error);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(10m, w.Cola.StockQuantity);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash);
        Assert.Empty(w.Audit.Actions);
    }

    [Fact]
    public async Task Staff_discount_works_up_to_the_admin_cap_once_the_admin_enables_it()
    {
        var w = new World(new Settings(("Sales:AllowStaffDiscount", "1")));
        var discount = new DiscountRequest(DiscountType.Percent, 10m, "staff goodwill");

        // 60 subtotal, 10% = 6 (exactly the Admin cap), total 54.
        var quote = await w.Handler.QuoteAsync(w.Quote(discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));
        Assert.True(quote.IsSuccess, quote.Error);
        Assert.Equal(6m, quote.Value!.DiscountAmount);
        Assert.Equal(54m, quote.Value.Total);

        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));
        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(6m, sale.Value!.DiscountAmount);
        Assert.Equal(54m, sale.Value.Total);
        Assert.Equal(54m, sale.Value.PaidTotal);
        Assert.Equal(Staff, sale.Value.CreatedById);

        // Revenue is the cash actually collected: the drawer grows by 54, not 60.
        Assert.Equal(154m, w.Shifts.Shift.ExpectedCash);
        Assert.Single(w.Sales.Rows);
        Assert.Contains("Sale.PaidWithDiscount", w.Audit.Actions);
    }

    [Fact]
    public async Task Staff_discount_above_the_admin_cap_is_refused_even_when_the_toggle_is_on()
    {
        var w = new World(new Settings(("Sales:AllowStaffDiscount", "1")));

        // 20% of 60 = 12, above the 10% Admin cap of 6.
        var discount = new DiscountRequest(DiscountType.Percent, 20m, "too much");
        var quote = await w.Handler.QuoteAsync(w.Quote(discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(discount: discount, lines: new SaleLineInput(w.Cola.Id, 3)));

        Assert.False(quote.IsSuccess);
        Assert.Contains("above the maximum allowed", quote.Error);
        Assert.False(sale.IsSuccess);
        Assert.Contains("above the maximum allowed", sale.Error);
        Assert.Empty(w.Sales.Rows);
        Assert.Equal(100m, w.Shifts.Shift.ExpectedCash);
    }

    [Fact]
    public async Task Staff_discount_still_needs_a_reason_when_the_toggle_is_on()
    {
        var w = new World(new Settings(("Sales:AllowStaffDiscount", "1")));

        var quote = await w.Handler.QuoteAsync(w.Quote(discount: new DiscountRequest(DiscountType.Fixed, 5m, "   "), lines: new SaleLineInput(w.Cola.Id, 1)));

        Assert.False(quote.IsSuccess);
        Assert.Equal("A discount reason is required.", quote.Error);
    }

    [Fact]
    public async Task The_staff_toggle_does_not_change_what_an_admin_can_do()
    {
        // Stored value 0: Admin discounts are unaffected by the staff switch.
        var w = new World(new Settings(("Sales:AllowStaffDiscount", "0")));
        var sale = await w.Handler.CheckoutCashAsync(w.Checkout(admin: true, discount: new DiscountRequest(DiscountType.Percent, 10m, "promo"), lines: new SaleLineInput(w.Cola.Id, 3)));

        Assert.True(sale.IsSuccess, sale.Error);
        Assert.Equal(54m, sale.Value!.Total);
    }

    [Fact]
    public async Task A_staff_toggle_value_outside_0_or_1_falls_back_to_off()
    {
        // A tampered or hand-written row (5 is outside the catalog range) must not unlock staff discounts.
        var w = new World(new Settings(("Sales:AllowStaffDiscount", "5")));

        var quote = await w.Handler.QuoteAsync(w.Quote(discount: new DiscountRequest(DiscountType.Fixed, 5m, "no"), lines: new SaleLineInput(w.Cola.Id, 1)));

        Assert.False(quote.IsSuccess);
        Assert.Equal("Only an Admin can apply a discount.", quote.Error);
    }
}

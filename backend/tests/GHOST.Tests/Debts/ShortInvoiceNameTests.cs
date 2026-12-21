using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Customers;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Debts;

/// <summary>
/// Owner (4 Dec 2026): the cashier records a debt only from an invoice that is short, and he must write the name of the
/// person who owes it. No debt row may exist without a name on it. The domain already refuses a nameless debt; these
/// tests drive the whole checkout handler, which is what the endpoint calls, so the claim is pinned where the rule meets
/// the request: nothing is written, no cash moves and no stock leaves when the name is missing.
/// </summary>
public sealed class ShortInvoiceNameTests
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
        public Task<Session?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Session?> GetActiveByDeviceAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Session?>(null);
        public Task<Device?> GetDeviceForStartAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Device?>(null);
        public Task<Shift?> GetShiftAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(null);
        public Task AddAsync(Session session, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Items : ISessionItemRepository
    {
        public Task AddAsync(SessionItem item, CancellationToken ct = default) => Task.CompletedTask;
        public Task<SessionItem?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<SessionItem?>(null);
        public Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(new List<SessionItem>());
        public Task<IReadOnlyList<SessionItem>> ListUnchargedFromCancelledAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(new List<SessionItem>());
        public Task<IReadOnlyList<SessionItem>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionItem>>(new List<SessionItem>());
    }

    /// <summary>The customers list, as the cashier's picker reads it.</summary>
    private sealed class People(params Customer[] rows) : ICustomerStore
    {
        public List<Customer> Added = new();
        public Task<IReadOnlyList<Customer>> ListAsync(string? search, int take, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Customer>>(rows.ToList());
        public Task<Customer?> FindByNormalizedNameAsync(string normalizedName, CancellationToken ct = default)
            => Task.FromResult(rows.FirstOrDefault(c => c.NormalizedName == normalizedName));
        public Task<Customer?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(rows.FirstOrDefault(c => c.Id == id));
        public Task AddAsync(Customer customer, CancellationToken ct = default) { Added.Add(customer); return Task.CompletedTask; }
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
        public Sales Sales = new();
        public Products Products = new();
        public OneShift Shifts = new();
        public Audit Audit = new();
        public Product Cola;
        public Customer? Person;
        public SaleHandler Handler;

        public World(Customer? person = null)
        {
            Person = person;
            var day = new BusinessDay(new DateOnly(2026, 12, 4));
            Shifts.Shift = day.OpenShift(Staff, 100m);
            Cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);
            Cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 12m);
            Products.Map[Cola.Id] = Cola;
            Handler = new SaleHandler(Sales, Products, Shifts, new Sessions(), new Uow(), Audit, StockGates.Open,
                customers: new People(person is null ? Array.Empty<Customer>() : new[] { person }), sessionItems: new Items());
        }

        /// <summary>A 40 pound invoice with 30 received and the cashier choosing to record the 10 as a debt.</summary>
        public CheckoutCommand ShortInvoice(string? name = null, Guid? customerId = null)
            => new(Shifts.Shift.Id, Staff, false, new List<SaleLineInput> { new(Cola.Id, 2) }, null, null,
                "short-" + Guid.NewGuid().ToString("N"), AmountReceived: 30m, CustomerName: name, CustomerId: customerId,
                SpecialPrice: false, AllowDebt: true);

        /// <summary>
        /// Nothing was written: no invoice row, no cash in the drawer, no audit row. Two things are deliberately not
        /// asserted here, because this harness has no database behind it: the invoice number is taken before the rule
        /// runs and released on the refusal (the existing unused-number note), and the stock movement is applied in memory
        /// before the name is checked, so the transaction rollback in the handler is what keeps it out of the database.
        /// The SQL Server suite is where a persisted-movement claim belongs.
        /// </summary>
        public void AssertNothingHappened()
        {
            Assert.Empty(Sales.Rows);
            Assert.Equal(100m, Shifts.Shift.ExpectedCash);
            Assert.Empty(Audit.Actions);
        }
    }

    [Fact]
    public async Task A_short_invoice_with_no_name_is_refused_and_writes_nothing()
    {
        var w = new World();

        var result = await w.Handler.CheckoutCashAsync(w.ShortInvoice());

        Assert.False(result.IsSuccess);
        Assert.Contains("customer name is required", result.Error, StringComparison.OrdinalIgnoreCase);
        w.AssertNothingHappened();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_name_is_refused_the_same_way(string name)
    {
        var w = new World();

        var result = await w.Handler.CheckoutCashAsync(w.ShortInvoice(name));

        Assert.False(result.IsSuccess);
        Assert.Contains("customer name is required", result.Error, StringComparison.OrdinalIgnoreCase);
        w.AssertNothingHappened();
    }

    [Fact]
    public async Task A_short_invoice_for_a_picked_person_carries_that_person_s_name()
    {
        var person = Customer.Create("سلمى", null, Admin);
        var w = new World(person);

        var result = await w.Handler.CheckoutCashAsync(w.ShortInvoice(customerId: person.Id));

        Assert.True(result.IsSuccess, result.Error);
        var sale = w.Sales.Rows.Single();
        Assert.Equal("سلمى", sale.DebtCustomerName);
        Assert.Equal(10m, sale.DebtAmount);
        Assert.Equal(person.Id, sale.CustomerId);
        Assert.Equal(130m, w.Shifts.Shift.ExpectedCash); // 100 opening + the 30 that was really received
    }

    [Fact]
    public async Task A_short_invoice_for_a_person_who_is_not_on_the_list_is_refused_and_writes_nothing()
    {
        var w = new World();

        var result = await w.Handler.CheckoutCashAsync(w.ShortInvoice(customerId: Guid.NewGuid()));

        Assert.False(result.IsSuccess);
        Assert.Contains("customer was not found", result.Error, StringComparison.OrdinalIgnoreCase);
        w.AssertNothingHappened();
    }

    [Fact]
    public async Task A_name_typed_by_hand_is_trimmed_and_kept_on_the_debt()
    {
        var w = new World();

        var result = await w.Handler.CheckoutCashAsync(w.ShortInvoice("  أحمد  "));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("أحمد", w.Sales.Rows.Single().DebtCustomerName);
    }
}

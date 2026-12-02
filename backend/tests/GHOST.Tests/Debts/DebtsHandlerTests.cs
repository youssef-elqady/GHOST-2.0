using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Debts;

/// <summary>Recording a later payment against a debt: cash into the one open drawer, once, never above the remainder, audited.</summary>
public sealed class DebtsHandlerTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Store(Sale sale) : IDebtStore
    {
        public List<DebtPayment> Payments { get; } = new();
        public Task<Sale?> GetSaleAsync(Guid saleId, CancellationToken ct = default) => Task.FromResult<Sale?>(saleId == sale.Id ? sale : null);
        public Task<decimal> PaidAsync(Guid saleId, CancellationToken ct = default) => Task.FromResult(Payments.Sum(p => p.Amount));
        public Task<DebtPayment?> GetByKeyAsync(Guid userId, string key, CancellationToken ct = default) => Task.FromResult(Payments.FirstOrDefault(p => p.IdempotencyKey == key));
        public Task AddAsync(DebtPayment payment, CancellationToken ct = default) { Payments.Add(payment); return Task.CompletedTask; }
        public Task<DebtSummary> ListAsync(string? status, string? search, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DebtDetail?> GetAsync(Guid saleId, CancellationToken ct = default)
        {
            var paid = Payments.Sum(p => p.Amount);
            var row = new DebtRow(sale.Id, sale.InvoiceNumber, sale.DebtCustomerName!, sale.DebtAmount, paid, sale.DebtAmount - paid, DateTimeOffset.UtcNow, "Open");
            return Task.FromResult<DebtDetail?>(new DebtDetail(row, new List<DebtPaymentRow>()));
        }
    }

    private sealed class Shifts(params Shift[] open) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult(open.FirstOrDefault(s => s.Id == id));
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(open.FirstOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(open);
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(open);
        public Task<bool> HandoverExistsAsync(Guid a, Guid b, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover h, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Uow : IUnitOfWork
    {
        public int Saves;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) { Saves++; return Task.FromResult(1); }
    }

    private sealed class Audit : IAuditTrail
    {
        public List<string> Actions { get; } = new();
        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null) => Actions.Add(action);
    }

    private static (DebtsHandler handler, Store store, Shift shift, Sale sale, Audit audit, Uow uow) Setup(int openShifts = 1)
    {
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Staff, 100m);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "رصيد", unitCost: 5m);
        var sale = Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2m) }, null, null, "k1", 10m, "أحمد", allowDebt: true); // debt 30
        var store = new Store(sale);
        var audit = new Audit();
        var uow = new Uow();
        var shifts = openShifts == 1 ? new Shifts(shift) : new Shifts();
        return (new DebtsHandler(store, shifts, uow, audit), store, shift, sale, audit, uow);
    }

    [Fact]
    public async Task Payment_GoesIntoTheOpenDrawer_AndIsAudited()
    {
        var (h, store, shift, sale, audit, uow) = Setup();
        var before = shift.ExpectedCash;
        var result = await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 12m, Admin, null, "p1"));
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(before + 12m, shift.ExpectedCash);
        Assert.Single(store.Payments);
        Assert.Contains("Debt.PaymentRecorded", audit.Actions);
        Assert.Equal(1, uow.Saves);
    }

    [Fact]
    public async Task SameKeyTwice_ChangesNothingTheSecondTime()
    {
        var (h, store, shift, sale, audit, uow) = Setup();
        await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 12m, Admin, null, "p1"));
        var after = shift.ExpectedCash;
        var again = await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 12m, Admin, null, "p1"));
        Assert.True(again.IsSuccess);
        Assert.Single(store.Payments);
        Assert.Equal(after, shift.ExpectedCash);
        Assert.Equal(1, uow.Saves);
    }

    [Fact]
    public async Task MoreThanTheRemainder_IsRefused_AndNothingMoves()
    {
        var (h, store, shift, sale, _, _) = Setup();
        var before = shift.ExpectedCash;
        var result = await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 30.01m, Admin, null, "p2"));
        Assert.False(result.IsSuccess);
        Assert.Empty(store.Payments);
        Assert.Equal(before, shift.ExpectedCash);
    }

    [Fact]
    public async Task ExactRemainder_SettlesIt_ThenAnotherPaymentIsRefused()
    {
        var (h, store, _, sale, _, _) = Setup();
        Assert.True((await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 30m, Admin, null, "a"))).IsSuccess);
        Assert.False((await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 1m, Admin, null, "b"))).IsSuccess);
        Assert.Single(store.Payments);
    }

    [Fact]
    public async Task NoOpenShift_IsRefused()
    {
        var (h, store, _, sale, _, _) = Setup(openShifts: 0);
        Assert.False((await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 5m, Admin, null, "c"))).IsSuccess);
        Assert.Empty(store.Payments);
    }

    [Fact]
    public async Task ASaleWithoutDebt_HasNothingToPay()
    {
        var (h, _, _, _, _, _) = Setup();
        Assert.False((await h.RecordPaymentAsync(new RecordDebtPaymentCommand(Guid.NewGuid(), 5m, Admin, null, "d"))).IsSuccess);
    }

    [Fact]
    public async Task KeyReusedForADifferentAmount_IsRefused()
    {
        var (h, store, _, sale, _, _) = Setup();
        await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 10m, Admin, null, "same"));
        var r = await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 20m, Admin, null, "same"));
        Assert.False(r.IsSuccess);
        Assert.Single(store.Payments);
    }

    [Fact]
    public async Task APaidDebtSale_CannotBeRefunded_AndTheDomainNeverLetsPaymentsExceedTheDebt()
    {
        var (h, _, shift, sale, _, _) = Setup();
        await h.RecordPaymentAsync(new RecordDebtPaymentCommand(sale.Id, 10m, Admin, null, "r1"));
        Assert.Equal(20m, sale.DebtRemaining);
        Assert.Throws<GHOST.Domain.Exceptions.BusinessRuleValidationException>(() => sale.ApplyDebtPayment(20.01m));
        var ex = Assert.Throws<GHOST.Domain.Exceptions.BusinessRuleValidationException>(() =>
            sale.RefundAll(Admin, "سبب", false, shift, new Dictionary<Guid, Product>()));
        Assert.Contains("debt payments", ex.Message);
    }
}

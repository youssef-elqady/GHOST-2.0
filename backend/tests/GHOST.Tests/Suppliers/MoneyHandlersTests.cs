using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Expenses;
using GHOST.Application.Payables;
using GHOST.Application.Suppliers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Suppliers;

/// <summary>Handler-level checks for expenses and supplier payments: drawer cash moves once, and reversals return it once.</summary>
public sealed class MoneyHandlersTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private const string Supplier = "مورد تجريبي";

    private sealed class Ledger : IMoneyLedgerRepository
    {
        public readonly List<SupplierPayment> Payments = new();
        public readonly List<ExpenseEntry> Expenses = new();
        public bool HasReceipts = true;

        public decimal Balance = 1000m;
        public Task<bool> SupplierHasReceiptsAsync(string n, CancellationToken ct = default) => Task.FromResult(HasReceipts);
        public Task<decimal> SupplierBalanceAsync(string n, CancellationToken ct = default) => Task.FromResult(Balance);
        public Task AddPaymentAsync(SupplierPayment p, CancellationToken ct = default) { Payments.Add(p); return Task.CompletedTask; }
        public Task<SupplierPayment?> GetPaymentAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Payments.FirstOrDefault(p => p.Id == id));
        public Task<bool> PaymentAlreadyReversedAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Payments.Any(p => p.ReversalOfId == id));
        public Task AddExpenseAsync(ExpenseEntry e, CancellationToken ct = default) { Expenses.Add(e); return Task.CompletedTask; }
        public Task<ExpenseEntry?> GetExpenseAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Expenses.FirstOrDefault(e => e.Id == id));
        public Task<bool> ExpenseAlreadyReversedAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Expenses.Any(e => e.ReversalOfId == id));
        public Task<bool> StaffExistsAsync(Guid id, CancellationToken ct = default) => Task.FromResult(true);
        public Task<StaffSalaryTerm?> LatestSalaryTermAsync(Guid id, CancellationToken ct = default) => Task.FromResult<StaffSalaryTerm?>(null);
        public Task AddSalaryTermAsync(StaffSalaryTerm t, CancellationToken ct = default) => Task.CompletedTask;
        public Task<StaffSalaryMonth?> SalaryMonthAsync(Guid id, DateOnly month, CancellationToken ct = default) => Task.FromResult<StaffSalaryMonth?>(null);
        public Task AddSalaryMonthAsync(StaffSalaryMonth m, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddConsumptionAsync(StaffConsumption c, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StaffConsumption?> GetConsumptionAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ConsumptionAlreadyReversedAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>The payables store the expense handler writes an outside expense's payable into (design 3).</summary>
    private sealed class Payables : IAdminPayableStore
    {
        public readonly List<AdminPayable> Added = new();
        public readonly List<AdminPayableSettlement> Settlements = new();
        public Task AddAsync(AdminPayable p, CancellationToken ct = default) { Added.Add(p); return Task.CompletedTask; }
        public Task<AdminPayable?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Added.FirstOrDefault(p => p.Id == id));
        public Task<AdminPayable?> ForExpenseAsync(Guid expenseEntryId, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(p => p.ExpenseEntryId == expenseEntryId));
        public Task<AdminPayableSettlement?> SettlementByKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Settlements.FirstOrDefault(s => s.IdempotencyKey == key));
        public Task<bool> ExpenseReversedAsync(Guid expenseEntryId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class Shifts(params Shift[] open) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult(open.FirstOrDefault(s => s.Id == id));
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(open.FirstOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(open.Where(s => s.StaffUserId == userId && s.Status == ShiftStatus.Open).ToList());
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(open.Where(s => s.Status == ShiftStatus.Open).ToList());
        public Task<bool> HandoverExistsAsync(Guid f, Guid t, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover h, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    /// <summary>The audit trail is required by the handler; these tests are about cash, so this one records nothing.</summary>
    private sealed class NoAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) { }
    }

    private static Shift OpenShift(decimal cash = 100m)
        => new BusinessDay(DateOnly.FromDateTime(DateTime.UtcNow)).OpenShift(Guid.NewGuid(), cash);

    [Fact]
    public async Task DrawerExpense_TakesCashOnce_AndReversalGivesItBack()
    {
        var shift = OpenShift(100m);
        var ledger = new Ledger();
        var handler = new ExpensesHandler(ledger, new Shifts(shift), new Uow(), new NoAudit(), new Payables());

        var recorded = await handler.RecordAsync(new RecordExpenseEntryCommand(Admin, "مستلزمات", 30m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, null, "k1"));
        Assert.True(recorded.IsSuccess, recorded.Error);
        Assert.Equal(70m, shift.ExpectedCash);

        var reversed = await handler.ReverseAsync(new ReverseExpenseEntryCommand(Admin, recorded.Value!.ExpenseId, "خطأ"));
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(100m, shift.ExpectedCash);

        var again = await handler.ReverseAsync(new ReverseExpenseEntryCommand(Admin, recorded.Value!.ExpenseId, null));
        Assert.False(again.IsSuccess);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public async Task OutsideExpense_DoesNotTouchTheDrawer()
    {
        var shift = OpenShift(100m);
        var handler = new ExpensesHandler(new Ledger(), new Shifts(shift), new Uow(), new NoAudit(), new Payables());

        var recorded = await handler.RecordAsync(new RecordExpenseEntryCommand(Admin, "إيجار", 500m, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, "k2"));

        Assert.True(recorded.IsSuccess, recorded.Error);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Theory]
    [InlineData("مرتبات", false)]   // a salary needs a staff member
    [InlineData("سلف", false)]      // an advance needs a staff member
    [InlineData("إيجار", true)]     // rent cannot be tied to a staff member
    public async Task StaffMember_IsRequiredForSalaryAndAdvance_AndRefusedForOtherCategories(string category, bool withStaff)
    {
        var handler = new ExpensesHandler(new Ledger(), new Shifts(OpenShift(100m)), new Uow(), new NoAudit(), new Payables());
        var result = await handler.RecordAsync(new RecordExpenseEntryCommand(Admin, category, 10m, DateTimeOffset.UtcNow, MoneySource.Outside, withStaff ? Guid.NewGuid() : null, null, "kc" + category));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task DrawerExpense_WithNoOpenShift_IsRefused()
    {
        var handler = new ExpensesHandler(new Ledger(), new Shifts(), new Uow(), new NoAudit(), new Payables());

        var result = await handler.RecordAsync(new RecordExpenseEntryCommand(Admin, "مستلزمات", 30m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, null, "k3"));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task DrawerPayment_WritesOneCashRow_AndReversalReturnsItOnce()
    {
        var shift = OpenShift(100m);
        var ledger = new Ledger();
        var handler = new SupplierPaymentsHandler(ledger, new Shifts(shift), new Uow());

        var paid = await handler.RecordAsync(new RecordSupplierPaymentCommand(Admin, Supplier, 40m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, null, null, "p1"));
        Assert.True(paid.IsSuccess, paid.Error);
        Assert.Equal(60m, shift.ExpectedCash);

        var reversed = await handler.ReverseAsync(new ReverseSupplierPaymentCommand(Admin, paid.Value!.PaymentId, null));
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(100m, shift.ExpectedCash);

        var again = await handler.ReverseAsync(new ReverseSupplierPaymentCommand(Admin, paid.Value!.PaymentId, null));
        Assert.False(again.IsSuccess);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public async Task Payment_ToAnUnknownSupplier_IsRefused()
    {
        var shift = OpenShift(100m);
        var handler = new SupplierPaymentsHandler(new Ledger { HasReceipts = false }, new Shifts(shift), new Uow());

        var result = await handler.RecordAsync(new RecordSupplierPaymentCommand(Admin, "غير موجود", 10m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, null, null, "p2"));

        Assert.False(result.IsSuccess);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public async Task PaymentBiggerThanTheBalance_IsRefused()
    {
        // E4 (design pending): today an overpayment is accepted. This test states the proposed rule and fails until it is built.
        var shift = OpenShift(100m);
        var ledger = new Ledger { Balance = 0m };
        var handler = new SupplierPaymentsHandler(ledger, new Shifts(shift), new Uow());

        // The fake reports a balance of 0, so any payment is bigger than what is owed.
        var result = await handler.RecordAsync(new RecordSupplierPaymentCommand(Admin, Supplier, 10m, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, null, "p3"));

        Assert.False(result.IsSuccess);
    }

    /// <summary>0011: a treasury settlement leaves the drawer at payment time, so its reversal has to come back into the
    /// open drawer as an Adjustment In. Before this, the reversal returned the supplier's balance and left the cash where
    /// the settlement put it, so the drawer never saw the money again.</summary>
    [Fact]
    public async Task TreasuryPayment_ReversalPutsTheCashBackInTheDrawer()
    {
        var shift = OpenShift(100m);
        var ledger = new Ledger();
        var payment = SupplierPayment.Record(Supplier, 40m, DateTimeOffset.UtcNow, MoneySource.Treasury, Admin);
        ledger.Payments.Add(payment);
        var handler = new SupplierPaymentsHandler(ledger, new Shifts(shift), new Uow());

        var reversed = await handler.ReverseAsync(new ReverseSupplierPaymentCommand(Admin, payment.Id, null));

        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(140m, shift.ExpectedCash);
        Assert.NotNull(reversed.Value!.CashTransactionId);
        // The opening balance is a cash row too, so the assertion is on the reversal's own row: 40 back in, nothing else.
        var cash = Assert.Single(shift.CashTransactions, c => c.Amount == 40m);
        Assert.Equal(CashDirection.In, cash.Direction);
    }

    /// <summary>With no single open shift the reversal has nowhere to put the cash, so it is refused and nothing is
    /// written: no reversal row, no half-returned payment.</summary>
    [Fact]
    public async Task TreasuryPayment_ReversalWithNoSingleOpenShift_IsRefused()
    {
        var ledger = new Ledger();
        var payment = SupplierPayment.Record(Supplier, 40m, DateTimeOffset.UtcNow, MoneySource.Treasury, Admin);
        ledger.Payments.Add(payment);
        var handler = new SupplierPaymentsHandler(ledger, new Shifts(), new Uow());

        var reversed = await handler.ReverseAsync(new ReverseSupplierPaymentCommand(Admin, payment.Id, null));

        Assert.False(reversed.IsSuccess);
        Assert.Contains("no single open shift", reversed.Error);
        Assert.Single(ledger.Payments);
        Assert.DoesNotContain(ledger.Payments, p => p.IsReversal);
    }

    /// <summary>The expense side of the same rule: a treasury expense that rode the closed shift's remainder is returned
    /// to the single open drawer, not left on the books alone.</summary>
    [Fact]
    public async Task TreasuryExpense_ReversalPutsTheCashBackInTheDrawer()
    {
        var open = OpenShift(100m);
        var closed = new BusinessDay(DateOnly.FromDateTime(DateTime.UtcNow)).OpenShift(Guid.NewGuid(), 0m);
        closed.Close(0m, "E2E: closed before the reversal");
        var ledger = new Ledger();
        var expense = ExpenseEntry.Record("مستلزمات", 30m, DateTimeOffset.UtcNow, MoneySource.Treasury, Admin,
            shiftId: closed.Id, cashTransactionId: Guid.NewGuid());
        ledger.Expenses.Add(expense);
        var handler = new ExpensesHandler(ledger, new Shifts(open, closed), new Uow(), new NoAudit(), new Payables());

        var reversed = await handler.ReverseAsync(new ReverseExpenseEntryCommand(Admin, expense.Id, "خطأ في المبلغ"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(130m, open.ExpectedCash);
        Assert.NotNull(reversed.Value!.CashTransactionId);
    }
}

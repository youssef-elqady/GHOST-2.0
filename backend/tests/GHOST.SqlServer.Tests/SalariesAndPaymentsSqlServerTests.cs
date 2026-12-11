using GHOST.Application.Cash;
using GHOST.Application.Consumption;
using GHOST.Application.Expenses;
using GHOST.Application.Suppliers;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>Salary page and supplier payment reversal on a real SQL Server (CI scratch database only).</summary>
public sealed class SalariesAndPaymentsSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public SalariesAndPaymentsSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();


    /// <summary>
    /// The owner's ruling of 3 Dec 22:35: a session cancelled inside its first five minutes costs nothing, is not a staff
    /// shortage or debt, and the admin report says who cancelled it and when. Runs the real handler, then reads the report.
    /// </summary>
    [ScratchFact]
    public async Task A_cancelled_session_costs_nothing_and_the_report_says_who_and_when()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();

        Guid sessionId;
        await using (var db = ScratchDb.NewContext())
        {
            var device = new GHOST.Domain.Entities.Device("CI-CANCEL-" + Guid.NewGuid().ToString("N")[..6], "بلايستيشن");
            // The device is playing, as it is when a session really starts; a cancelled session frees it.
            device.SetRate(GHOST.Domain.Enums.PlayType.Single, 20m);
            device.MarkAsRunning(GHOST.Domain.Enums.PlayType.Single);
            db.Devices.Add(device);
            var session = new GHOST.Domain.Entities.Session(shiftId, device.Id, GHOST.Domain.Enums.PlayType.Single, 60m);
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            sessionId = session.Id;

            var handler = new GHOST.Application.Sessions.CancelSessionHandler(
                new GHOST.Infrastructure.Persistence.Repositories.SessionRepository(db),
                new GHOST.Infrastructure.Persistence.UnitOfWork(db),
                new GHOST.Infrastructure.Persistence.AuditTrail(db),
                new GHOST.Application.Sessions.SessionPolicy());

            var cancelled = await handler.HandleAsync(new GHOST.Application.Sessions.CancelSessionCommand(
                sessionId, shiftId, staff, false, GHOST.Domain.Enums.SessionCancelReason.ChangedMind, "العميل غير رأيه"));
            Assert.True(cancelled.IsSuccess, cancelled.Error);
            Assert.Equal(0m, cancelled.Value!.Amount);
            Assert.False(cancelled.Value.IsVoided);
        }

        await using var read = ScratchDb.NewContext();
        var rows = await new GHOST.Infrastructure.Persistence.ReportQueries(read)
            .GetSessionCancellationsAsync(DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(2));
        var row = Assert.Single(rows, r => r.SessionId == sessionId);
        Assert.Equal(0m, row.Amount);
        Assert.False(row.IsVoided);
        Assert.Contains("ChangedMind", row.Reason);
        Assert.NotNull(row.CancelledByName);
        Assert.True(row.CancelledAt > row.StartedAt.AddSeconds(-1));

        // Nothing reached the drawer: the shift still expects exactly what it opened with.
        var shift = await new GHOST.Infrastructure.Persistence.Repositories.ShiftRepository(read).GetWithCashAsync(shiftId);
        Assert.Equal(100m, shift!.ExpectedCash);
    }

    [ScratchFact]
    public async Task Salary_page_deducts_paid_salary_drawer_advance_and_staff_consumption()
    {
        var staff = await ScratchDb.SeedStaffRoleUserAsync("sal");
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 25m, stock: 10);
        var month = DateOnly.FromDateTime(DateTime.UtcNow);

        await using (var db = ScratchDb.NewContext())
        {
            var handler = new ExpensesHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new AdminPayableStore(db));
            var salary = await handler.SetSalaryAsync(new SetSalaryCommand(admin, staff, 3000m, new DateOnly(month.Year, month.Month, 1)));
            Assert.True(salary.IsSuccess, salary.Error);
            var paid = await handler.RecordAsync(new RecordExpenseEntryCommand(
                admin, "مرتبات", 1000m, DateTimeOffset.UtcNow, MoneySource.Outside, staff, "ci", "ci-sal-" + Guid.NewGuid()));
            Assert.True(paid.IsSuccess, paid.Error);
        }

        // An advance handed out of the shift drawer by the cashier (the "withdrawal, advance" path of the cash screen).
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            shift!.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 60m, admin, "سلفة", WithdrawalCategory.Advance.ToString(), staff,
                idempotencyKey: "ci-adv-" + Guid.NewGuid());
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            var handler = new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db));
            var taken = await handler.RecordAsync(new RecordConsumptionCommand(admin, staff, productId, 2m, DateTimeOffset.UtcNow, null));
            Assert.True(taken.IsSuccess, taken.Error);
        }

        await using var read = ScratchDb.NewContext();
        var page = await new ExpenseQueries(read).GetSalariesAsync(month);
        var row = Assert.Single(page.Items, i => i.StaffUserId == staff);

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(1000m, row.Paid);
        // S2: 60 advance from the drawer + 50 taken (2 x 25) must both be deducted. (The scratch drawer holds only 100.)
        Assert.Equal(110m, row.Advances);
        // This person worked no shift this month, so the month owes nothing (owner, 7 Dec 2026: due is what the worked part
        // earned, not the full salary), and what they took stands as owed back. Before that decision this read 1,890, which
        // paid them a month they never worked.
        Assert.Equal(0m, row.Due);
        Assert.Equal(-1110m, row.Remaining);
    }

    [ScratchFact]
    public async Task Two_parallel_reversals_of_one_supplier_payment_leave_exactly_one_reversal()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = "مورد-ci-" + Guid.NewGuid().ToString("N")[..8];

        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var product = await db.Products.SingleAsync(p => p.Id == productId);
            var receipt = StockReceipt.Receive(
                shift!, staff, supplier,
                new[] { new StockReceipt.Line(product, 10m, 5m, null) },
                invoiceReference: "ci-inv", paymentTerms: StockReceiptPaymentTerms.OnCredit);
            // Receive now records the receipt as approved, so no separate Approve call is needed here.
            Assert.Equal(StockReceiptStatus.Approved, receipt.Status); // only approved credit receipts count toward what is owed
            db.StockReceipts.Add(receipt);
            await db.SaveChangesAsync();
        }

        Guid paymentId;
        await using (var db = ScratchDb.NewContext())
        {
            var pay = await new SupplierPaymentsHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db))
                .RecordAsync(new RecordSupplierPaymentCommand(admin, supplier, 20m, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, "ci", "ci-pay-" + Guid.NewGuid()));
            Assert.True(pay.IsSuccess, pay.Error);
            paymentId = pay.Value!.PaymentId;
        }

        async Task<bool> ReverseAsync()
        {
            await using var db = ScratchDb.NewContext();
            try
            {
                var r = await new SupplierPaymentsHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db))
                    .ReverseAsync(new ReverseSupplierPaymentCommand(admin, paymentId, "ci"));
                return r.IsSuccess;
            }
            catch (DbUpdateException) { return false; }
        }

        await Task.WhenAll(ReverseAsync(), ReverseAsync());

        // E1: a double click must never put the 20 back twice.
        await using var check = ScratchDb.NewContext();
        Assert.Equal(1, await check.SupplierPayments.CountAsync(p => p.ReversalOfId == paymentId));
    }

    /// <summary>
    /// 0011, owner option A: a treasury settlement takes the money out of the open drawer, so its reversal has to put it
    /// back there as an Adjustment In. Before this the reversal returned the supplier's balance and left the drawer short
    /// by the whole payment, so the drawer never matched its own ledger again.
    /// </summary>
    [ScratchFact]
    public async Task A_treasury_payment_reversal_puts_the_cash_back_in_the_open_drawer()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = "مورد-خزينة-" + Guid.NewGuid().ToString("N")[..8];
        await SeedCreditAsync(shiftId, staff, productId, supplier);

        Guid paymentId;
        await using (var db = ScratchDb.NewContext())
        {
            var pay = await TreasuryPaymentsHandlerFor(db).RecordAsync(new RecordSupplierPaymentCommand(
                admin, supplier, 20m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, null, "ci", "ci-treasury-" + Guid.NewGuid()));
            Assert.True(pay.IsSuccess, pay.Error);
            paymentId = pay.Value!.PaymentId;
            // The settlement came out of the open drawer: 100 - 20.
            var paid = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            Assert.Equal(80m, paid!.ExpectedCash);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await TreasuryPaymentsHandlerFor(db).ReverseAsync(new ReverseSupplierPaymentCommand(admin, paymentId, "ci"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        await using var read = ScratchDb.NewContext();
        var shift = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        Assert.Equal(100m, shift!.ExpectedCash);
        var back = Assert.Single(shift.CashTransactions, c => c.Amount == 20m && c.Direction == CashDirection.In);
        Assert.Equal(CashTransactionType.Adjustment, back.Type);
        Assert.Equal(1, await read.SupplierPayments.CountAsync(p => p.ReversalOfId == paymentId));
        // The supplier is owed the 50 again, and the reversal is the row that says so.
        Assert.Equal(50m, await new MoneyLedgerRepository(read).SupplierBalanceAsync(supplier));
    }

    /// <summary>With no single open shift the reversal has nowhere to put the cash, so it is refused before anything is
    /// written: the payment keeps its place and no reversal row appears.</summary>
    [ScratchFact]
    public async Task A_treasury_payment_reversal_with_no_open_shift_is_refused()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = "مورد-خزينة-" + Guid.NewGuid().ToString("N")[..8];
        await SeedCreditAsync(shiftId, staff, productId, supplier);

        Guid paymentId;
        await using (var db = ScratchDb.NewContext())
        {
            var pay = await TreasuryPaymentsHandlerFor(db).RecordAsync(new RecordSupplierPaymentCommand(
                admin, supplier, 20m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, null, "ci", "ci-treasury-" + Guid.NewGuid()));
            Assert.True(pay.IsSuccess, pay.Error);
            paymentId = pay.Value!.PaymentId;
            // The drawer is counted at what it holds, so the close leaves no shortage behind: the only open shift is gone.
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            shift!.Close(80m, "ci: closed before the reversal");
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await TreasuryPaymentsHandlerFor(db).ReverseAsync(new ReverseSupplierPaymentCommand(admin, paymentId, "ci"));
            Assert.False(reversed.IsSuccess);
            Assert.Contains("no single open shift", reversed.Error);
        }

        await using var read = ScratchDb.NewContext();
        Assert.Equal(0, await read.SupplierPayments.CountAsync(p => p.ReversalOfId == paymentId));
        // The supplier still holds the payment: nothing was returned on paper either.
        Assert.Equal(30m, await new MoneyLedgerRepository(read).SupplierBalanceAsync(supplier));
    }

    /// <summary>A credit receipt of 10 x 5 puts 50 on the supplier's account, so a 20 payment is inside what is owed.</summary>
    private static async Task SeedCreditAsync(Guid shiftId, Guid staff, Guid productId, string supplier)
    {
        await using var db = ScratchDb.NewContext();
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        var product = await db.Products.SingleAsync(p => p.Id == productId);
        db.StockReceipts.Add(StockReceipt.Receive(
            shift!, staff, supplier,
            new[] { new StockReceipt.Line(product, 10m, 5m, null) },
            invoiceReference: "ci-treasury", paymentTerms: StockReceiptPaymentTerms.OnCredit));
        await db.SaveChangesAsync();
    }

    /// <summary>The payment handler with a real treasury behind it, as the API wires it.</summary>
    private static SupplierPaymentsHandler TreasuryPaymentsHandlerFor(GHOSTDbContext db) =>
        new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new GHOST.Infrastructure.Persistence.AuditTrail(db),
            new TreasuryHandler(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new GHOST.Infrastructure.Persistence.AuditTrail(db)));

    /// <summary>
    /// 0013, owner option A, on a real SQL Server: a day-rate person reads the same figure on both routes. Mahmoud on 200 a
    /// day, ten days present this month, nothing paid, 500 taken. The salaries page used to read Due 0 and Remaining -500
    /// (a debt on him) while the workers page read earned 2,000 and 1,500 owed to him.
    /// </summary>
    [ScratchFact]
    public async Task A_day_rate_person_reads_the_same_figure_on_the_salaries_page_and_the_workers_page()
    {
        // The drawer must hold the 500 he took as an advance, or the shift refuses the movement before the pages are read.
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var now = DateTimeOffset.UtcNow;
        var month = new DateOnly(now.Year, now.Month, 1);
        // A unique name: DayRateSqlServerTests seeds a worker with this name in the same scratch database, and the
        // normalized name is unique per worker.
        var worker = Worker.Create($"محمود صبري {Guid.NewGuid().ToString("N")[..6]}", admin);

        await using (var db = ScratchDb.NewContext())
        {
            db.Workers.Add(worker);
            db.WorkerDayRates.Add(WorkerDayRate.Set(worker.Id, 200m, month, admin));
            for (var day = 0; day < 10; day++)
                db.WorkerAttendance.Add(WorkerAttendance.Record(worker.Id, month.AddDays(day), WorkerAttendanceStatus.Present, admin, null));
            await db.SaveChangesAsync();
        }

        // The 500 he took, signed off on his card, with the drawer movement the row points at.
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var movement = shift!.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 500m, admin, "سلفة",
                WithdrawalCategory.Advance.ToString());
            db.WorkerWithdrawals.Add(WorkerWithdrawal.Record(worker.Id, 500m, shiftId, movement.Id, admin, "سلفة", "ci-13-" + Guid.NewGuid()));
            await db.SaveChangesAsync();
        }

        await using var read = ScratchDb.NewContext();
        var salaries = await new ExpenseQueries(read).GetSalariesAsync(month);
        var onSalaries = Assert.Single(salaries.Items, i => i.WorkerId == worker.Id);

        var balances = await new WorkersHandler(new WorkerStore(read), new ShiftRepository(read), new UnitOfWork(read),
                new GHOST.Infrastructure.Persistence.AuditTrail(read), new AttendanceStore(read), new ExpenseQueries(read))
            .BalancesAsync($"{month.Year:D4}-{month.Month:D2}", now);
        Assert.True(balances.IsSuccess, balances.Error);
        var onWorkers = Assert.Single(balances.Value!, b => b.WorkerId == worker.Id);

        _output.WriteLine($"salaries: monthly {onSalaries.MonthlyAmount}, due {onSalaries.Due}, paid {onSalaries.Paid}, advances {onSalaries.Advances}, remaining {onSalaries.Remaining}");
        _output.WriteLine($"workers:  earned {onWorkers.Earned}, withdrawn {onWorkers.Withdrawn}, balance {onWorkers.Balance}, days present {onWorkers.DaysPresent}, day rate {onWorkers.DayRate}");

        // The same two numbers, from two different queries, for the same person and the same month.
        Assert.Equal(2000m, onWorkers.Earned);
        Assert.Equal(onWorkers.Earned, onSalaries.Due);
        Assert.Equal(500m, onSalaries.Advances);
        Assert.Equal(onWorkers.Balance, onSalaries.Remaining);
        Assert.Equal(1500m, onSalaries.Remaining);
    }
}

using GHOST.Application.Cash;
using GHOST.Application.Consumption;
using GHOST.Application.Expenses;
using GHOST.Application.Suppliers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>Salary page and supplier payment reversal on a real SQL Server (CI scratch database only).</summary>
public sealed class SalariesAndPaymentsSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task Salary_page_deducts_paid_salary_drawer_advance_and_staff_consumption()
    {
        var staff = await ScratchDb.SeedStaffRoleUserAsync("sal");
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 25m, stock: 10);
        var month = DateOnly.FromDateTime(DateTime.UtcNow);

        await using (var db = ScratchDb.NewContext())
        {
            var handler = new ExpensesHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db));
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
        Assert.Equal(1890m, row.Remaining);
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
}

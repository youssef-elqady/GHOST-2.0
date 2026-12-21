using GHOST.Application.Cash;
using GHOST.Application.Expenses;
using GHOST.Application.Payables;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Design 3 on a real database: what the venue owes the admin for an expense his own pocket paid, the repayment out of
/// the treasury, and the two guards that must hold on SQL Server and not only in memory - a repayment above what is
/// left, and two repayments saved at the same instant.
/// </summary>
public sealed class AdminPayablesSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db)
        => new(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));

    private static ExpensesHandler ExpensesFor(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
            new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));

    private static AdminPayablesHandler PayablesFor(GHOSTDbContext db)
        => new(new AdminPayableStore(db), TreasuryFor(db), new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));

    [ScratchFact]
    public async Task An_expense_from_his_pocket_is_owed_back_and_the_repayment_lowers_the_drawer()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        Guid payableId;
        await using (var db = ScratchDb.NewContext())
        {
            var paid = await ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, "إيجار", 400m, DateTimeOffset.UtcNow, MoneySource.Outside, null,
                "CI: rent from his own pocket", "admin-payable-ci-1"));
            Assert.True(paid.IsSuccess, paid.Error);

            var page = await new AdminPayableQueries(db).GetAsync(null, null);
            var row = page.Items.Single(i => i.ExpenseEntryId == paid.Value!.ExpenseId);
            payableId = row.Id;
            Assert.Equal(400m, row.Amount);
            Assert.Equal(400m, row.Remaining);
            Assert.Equal(admin, row.PayerId);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var settled = await PayablesFor(db).SettleAsync(
                new SettleAdminPayableCommand(admin, payableId, 150m, "دفعة أولى", "admin-payable-ci-tap-1"));
            Assert.True(settled.IsSuccess, settled.Error);
            Assert.NotNull(settled.Value!.CashTransactionId);

            var drawer = (await new ShiftRepository(db).GetWithCashAsync(shiftId))!.ExpectedCash;
            Assert.Equal(850m, drawer);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var page = await new AdminPayableQueries(db).GetAsync(null, null);
            var row = page.Items.Single(i => i.Id == payableId);
            Assert.Equal(150m, row.Settled);
            Assert.Equal(250m, row.Remaining);
            Assert.Single(page.Settlements, s => s.PayableId == payableId);
        }
    }

    [ScratchFact]
    public async Task The_same_tap_twice_pays_once()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var expenseId = await RecordOutsideAsync(admin, 300m, "admin-payable-ci-2");

        Guid payableId;
        await using (var db = ScratchDb.NewContext())
            payableId = (await new AdminPayableQueries(db).GetAsync(null, null)).Items.Single(i => i.ExpenseEntryId == expenseId).Id;

        await using (var db = ScratchDb.NewContext())
        {
            var first = await PayablesFor(db).SettleAsync(new SettleAdminPayableCommand(admin, payableId, 100m, null, "admin-payable-ci-tap-2"));
            var second = await PayablesFor(db).SettleAsync(new SettleAdminPayableCommand(admin, payableId, 100m, null, "admin-payable-ci-tap-2"));
            Assert.True(first.IsSuccess, first.Error);
            Assert.True(second.IsSuccess, second.Error);
        }

        await using (var db = ScratchDb.NewContext())
        {
            Assert.Single((await new AdminPayableQueries(db).GetAsync(null, null)).Settlements, s => s.PayableId == payableId);
            Assert.Equal(900m, (await new ShiftRepository(db).GetWithCashAsync(shiftId))!.ExpectedCash);
        }
    }

    [ScratchFact]
    public async Task Two_repayments_saved_at_the_same_moment_do_not_both_land()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var expenseId = await RecordOutsideAsync(admin, 400m, "admin-payable-ci-3");

        Guid payableId;
        await using (var db = ScratchDb.NewContext())
            payableId = (await new AdminPayableQueries(db).GetAsync(null, null)).Items.Single(i => i.ExpenseEntryId == expenseId).Id;

        // Both screens read the payable while nothing has been repaid, then both take 300 of the 400 owed.
        await using var first = ScratchDb.NewContext();
        await using var second = ScratchDb.NewContext();
        Assert.NotNull(await new AdminPayableStore(first).GetAsync(payableId));
        Assert.NotNull(await new AdminPayableStore(second).GetAsync(payableId));

        var a = await PayablesFor(first).SettleAsync(new SettleAdminPayableCommand(admin, payableId, 300m, null, null));
        var b = await PayablesFor(second).SettleAsync(new SettleAdminPayableCommand(admin, payableId, 300m, null, null));

        Assert.True(a.IsSuccess, a.Error);
        Assert.False(b.IsSuccess);

        await using var check = ScratchDb.NewContext();
        var page = await new AdminPayableQueries(check).GetAsync(null, null);
        Assert.Single(page.Settlements, s => s.PayableId == payableId);
        Assert.Equal(300m, page.Items.Single(i => i.Id == payableId).Settled);
        // One repayment left the drawer, not two.
        Assert.Equal(700m, (await new ShiftRepository(check).GetWithCashAsync(shiftId))!.ExpectedCash);
    }

    [ScratchFact]
    public async Task The_database_refuses_a_settled_amount_above_the_payable()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var expenseId = await RecordOutsideAsync(admin, 200m, "admin-payable-ci-4");

        await using var db = ScratchDb.NewContext();
        var payable = await db.AdminPayables.SingleAsync(p => p.ExpenseEntryId == expenseId);
        // Bypassing the domain rule on purpose: the CHECK constraint is the last line of defence.
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => db.Database.ExecuteSqlRawAsync(
            "UPDATE AdminPayables SET SettledAmount = Amount + 1 WHERE Id = {0}", payable.Id));
    }

    private static async Task<Guid> RecordOutsideAsync(Guid admin, decimal amount, string key)
    {
        await using var db = ScratchDb.NewContext();
        var paid = await ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
            admin, "كهربا", amount, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, key));
        Assert.True(paid.IsSuccess, paid.Error);
        return paid.Value!.ExpenseId;
    }
}

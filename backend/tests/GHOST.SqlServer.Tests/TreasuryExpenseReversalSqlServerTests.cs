using GHOST.Application.BusinessDays.OpenShift;
using GHOST.Application.Cash;
using GHOST.Application.Expenses;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// A characterisation test, not a fix (owner, 8 Dec 2026): what the three cash figures actually do today when an expense
/// is paid out of the treasury and then reversed. It asserts the current behaviour so the next decision is measured
/// against fact. No behaviour is changed here.
/// </summary>
public sealed class TreasuryExpenseReversalSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public TreasuryExpenseReversalSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db)
        => new(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));

    private static ExpensesHandler ExpensesFor(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));

    [ScratchFact]
    public async Task An_expense_paid_from_the_treasury_and_then_reversed_what_each_figure_does_today()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        const decimal expense = 40m;

        decimal drawerAfterPayment, poolAfterPayment;
        Guid expenseId;

        await using (var db = ScratchDb.NewContext())
        {
            var paid = await ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, "كهرباء", expense, DateTimeOffset.UtcNow, MoneySource.Treasury, null,
                "CI: an expense paid out of the treasury", null));
            Assert.True(paid.IsSuccess, paid.Error);
            expenseId = paid.Value!.ExpenseId;

            drawerAfterPayment = (await new ShiftRepository(db).GetWithCashAsync(shiftId))!.ExpectedCash;
            poolAfterPayment = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        decimal drawerAfterReversal, poolAfterReversal, drawsRecorded, cashInDrawerClosed, poolClosed;

        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            drawerAfterReversal = shift!.ExpectedCash;
            poolAfterReversal = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
            // What the treasury itself records for THIS payment: the collection row the settlement wrote, which the
            // reversal does not touch because a reversal writes a cash entry on the shift, not a collection. Scoped to
            // this expense by the key the settlement gives it; the scratch database carries other tests' collections.
            var draw = await db.Set<TreasuryDraw>().AsNoTracking()
                // The settlement stores the key it was given behind a "settle:" prefix, so match on the expense id.
                .SingleOrDefaultAsync(d => d.IdempotencyKey != null && d.IdempotencyKey.EndsWith(expenseId.ToString()));
            drawsRecorded = draw?.Amount ?? -1m;

            // Close the drawer at the cash it now holds, so the treasury answers from a closed drawer instead of the open one.
            shift.Close(drawerAfterReversal, "CI: counted at close");
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            cashInDrawerClosed = await new ShiftRepository(db).CashInDrawerNowAsync() ?? -1m;
            poolClosed = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
        }

        _output.WriteLine($"expense {expense} paid from the treasury on a drawer that opened at 100.00");
        _output.WriteLine($"(a) open drawer figure: after payment {drawerAfterPayment}, after reversal {drawerAfterReversal}");
        _output.WriteLine($"(b) treasury figure: after payment {poolAfterPayment}, after reversal {poolAfterReversal}, after the close {poolClosed}");
        _output.WriteLine($"(c) the two added together after the reversal: {drawerAfterReversal + poolAfterReversal}");
        _output.WriteLine($"(d) what the treasury records as having left the drawer: {drawsRecorded}");
        _output.WriteLine($"(e) cash in the drawer once it closed at its counted figure: {cashInDrawerClosed}");

        // (a) The drawer paid it and the drawer got it back.
        Assert.Equal(100m - expense, drawerAfterPayment);
        Assert.Equal(100m, drawerAfterReversal);

        // (b) While a shift is open the treasury's pool IS that drawer, so the two figures are the same money, not two piles.
        Assert.Equal(drawerAfterPayment, poolAfterPayment);
        Assert.Equal(drawerAfterReversal, poolAfterReversal);

        // (c) Added together they double count while a shift is open: the number is not money the venue holds.
        Assert.Equal(2 * drawerAfterReversal, drawerAfterReversal + poolAfterReversal);

        // (d) The collection row the payment wrote is still there after the reversal: the treasury still says the cash left.
        Assert.Equal(expense, drawsRecorded);

        // (e) Once the drawer closes, the treasury answers from that count and reads the cash that came back.
        Assert.Equal(drawerAfterReversal, cashInDrawerClosed);
        Assert.Equal(drawerAfterReversal, poolClosed);

        // (f) The owner's point 1, measured instead of argued: with the drawer closed the treasury figure IS the cash the
        // reversal put back into that drawer, so the money is back in the treasury as well as in the drawer.
        Assert.Equal(cashInDrawerClosed, poolClosed);
    }

    /// <summary>
    /// The audit's case (8 Dec 2026): an expense whose Source is Treasury and which carries no CashTransactionId, because
    /// it was paid while no shift was open, so the settlement took the money out of the closed drawer's remainder as a
    /// collection part. It used to reverse with no cash moving; the owner's rule of 8 Dec 2026 now returns the money to
    /// the one open drawer, and this is the test that measures it.
    /// </summary>
    [ScratchFact]
    public async Task An_expense_paid_from_the_treasury_with_no_shift_open_returns_its_cash_on_reversal()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        const decimal expense = 40m;

        // The paying shift closes at a counted 100, so there is a closed drawer for the settlement to take the money from.
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
            shift.Close(100m, "CI: counted at close");
            await db.SaveChangesAsync();
        }

        decimal poolBefore, poolAfterPayment, cashInDrawerAfterPayment;
        Guid expenseId;
        bool carriedCashRow;

        await using (var db = ScratchDb.NewContext())
        {
            poolBefore = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;

            var paid = await ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, "كهرباء", expense, DateTimeOffset.UtcNow, MoneySource.Treasury, null,
                "CI: a treasury expense paid with no shift open", null));
            Assert.True(paid.IsSuccess, paid.Error);
            expenseId = paid.Value!.ExpenseId;
            carriedCashRow = paid.Value.CashTransactionId is not null;

            poolAfterPayment = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
            cashInDrawerAfterPayment = await new ShiftRepository(db).CashInDrawerNowAsync() ?? -1m;
        }

        // A shift opens on what is left, and the expense is reversed while that shift is open - the audit's sequence.
        decimal drawerBeforeReversal, poolBeforeReversal, drawerAfterReversal, poolAfterReversal, cashInDrawerClosed, poolClosed, drawsForThisExpense;
        bool reversed;

        await using (var db = ScratchDb.NewContext())
        {
            var shifts = new ShiftRepository(db);
            var dayId = await db.Shifts.Where(s => s.Id == shiftId).Select(s => s.BusinessDayId).FirstAsync();
            var opened = await new OpenShiftHandler(new BusinessDayRepository(db), new UnitOfWork(db), new AuditTrail(db), null, shifts)
                .HandleAsync(new OpenShiftCommand(dayId, staff, poolAfterPayment));
            Assert.True(opened.IsSuccess, opened.Error);

            drawerBeforeReversal = (await shifts.GetWithCashAsync(opened.Value))!.ExpectedCash;
            poolBeforeReversal = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;

            var reversedResult = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            reversed = reversedResult.IsSuccess;

            drawerAfterReversal = (await shifts.GetWithCashAsync(opened.Value))!.ExpectedCash;
            poolAfterReversal = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
            drawsForThisExpense = await db.Set<TreasuryDraw>().AsNoTracking()
                .Where(d => d.IdempotencyKey != null && d.IdempotencyKey.EndsWith(expenseId.ToString()))
                .SumAsync(d => (decimal?)d.Amount) ?? -1m;

            var closing = await shifts.GetWithCashAsync(opened.Value);
            closing!.Close(drawerAfterReversal, "CI: counted at close");
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            cashInDrawerClosed = await new ShiftRepository(db).CashInDrawerNowAsync() ?? -1m;
            poolClosed = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
        }

        _output.WriteLine($"expense {expense} paid from the treasury with no shift open, reversed while a shift is open");
        _output.WriteLine($"treasury pool before the payment: {poolBefore}");
        _output.WriteLine($"treasury pool after the payment: {poolAfterPayment}, cash in the closed drawer: {cashInDrawerAfterPayment}");
        _output.WriteLine($"the expense carried a cash row: {carriedCashRow}");
        _output.WriteLine($"the reversal was accepted: {reversed}");
        _output.WriteLine($"open drawer before the reversal: {drawerBeforeReversal}, after the reversal: {drawerAfterReversal}");
        _output.WriteLine($"treasury pool before the reversal: {poolBeforeReversal}");
        _output.WriteLine($"treasury pool after the reversal: {poolAfterReversal}, after the close: {poolClosed}, cash in the closed drawer: {cashInDrawerClosed}");
        _output.WriteLine($"the treasury still records {drawsForThisExpense} as taken out for this expense");

        // The payment left no cash row on any shift: the money came out of the closed drawer's remainder instead.
        Assert.False(carriedCashRow);

        // It left the treasury: 100 in the drawer, 40 out of it, 60 left.
        Assert.Equal(100m, poolBefore);
        Assert.Equal(100m - expense, poolAfterPayment);
        Assert.Equal(100m - expense, cashInDrawerAfterPayment);

        // The reversal is accepted and the cash comes back into the open drawer: it holds the full 100 again.
        Assert.True(reversed);
        Assert.Equal(100m - expense, drawerBeforeReversal);
        Assert.Equal(100m, drawerAfterReversal);
        Assert.Equal(100m, poolAfterReversal);
        Assert.Equal(100m, cashInDrawerClosed);
        Assert.Equal(100m, poolClosed);

        // The owner's point 1, measured instead of argued: in each state the treasury's figure IS the drawer's figure, so
        // the cash the reversal returns is back in the treasury as well as in the drawer, and stays there after the close.
        Assert.Equal(drawerBeforeReversal, poolBeforeReversal);
        Assert.Equal(drawerAfterReversal, poolAfterReversal);
        Assert.Equal(cashInDrawerClosed, poolClosed);

        // The collection row that took the 40 out is still there, so the treasury still says the cash is gone.
        Assert.Equal(expense, drawsForThisExpense);
    }

    /// <summary>
    /// The one comparison the open-drawer assertions cannot make. While a shift is open the treasury's pool IS that
    /// shift's expected cash, so asserting the two are equal compares one field with itself and cannot fail for anything
    /// the reversal does. Once the drawer is closed the two figures come from two different queries - the treasury's
    /// closed-shift remainder and the repository's cash-in-drawer - and a draw taken after the close has to come off
    /// both, or the venue holds two different answers to the same question.
    /// </summary>
    [ScratchFact]
    public async Task A_collection_taken_after_the_close_comes_off_the_pool_and_the_drawer_by_the_same_amount()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
            shift.Close(100m, "CI: counted at close");
            await db.SaveChangesAsync();
        }

        decimal poolBefore, drawerBefore, poolAfter, drawerAfter;

        await using (var db = ScratchDb.NewContext())
        {
            poolBefore = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
            drawerBefore = await new ShiftRepository(db).CashInDrawerNowAsync() ?? -1m;

            var collected = await TreasuryFor(db).CollectAsync(
                new CollectFromTreasuryCommand(admin, 30m, "CI: the owner took it", null));
            Assert.True(collected.IsSuccess, collected.Error); // the collection saves itself
        }

        await using (var db = ScratchDb.NewContext())
        {
            poolAfter = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
            drawerAfter = await new ShiftRepository(db).CashInDrawerNowAsync() ?? -1m;
        }

        _output.WriteLine($"a drawer closed at 100, then the owner took 30 out of it");
        _output.WriteLine($"before the collection: pool {poolBefore}, drawer {drawerBefore}");
        _output.WriteLine($"after the collection:  pool {poolAfter}, drawer {drawerAfter}");

        Assert.Equal(100m, poolBefore);
        Assert.Equal(100m, drawerBefore);
        Assert.Equal(70m, poolAfter);
        Assert.Equal(70m, drawerAfter);
        Assert.Equal(poolAfter, drawerAfter);
    }
}

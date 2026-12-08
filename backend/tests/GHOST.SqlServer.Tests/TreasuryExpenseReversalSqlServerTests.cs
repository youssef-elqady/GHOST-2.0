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
        => new(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db));

    private static ExpensesHandler ExpensesFor(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), TreasuryFor(db));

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
                .SingleOrDefaultAsync(d => d.IdempotencyKey == $"expense-entry:{expenseId}");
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
    }
}

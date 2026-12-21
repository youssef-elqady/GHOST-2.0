using System.Text.Json;
using GHOST.API.Controllers;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Cash;
using GHOST.Application.Expenses;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Where an expense is paid from, at the endpoint the product receives an expense on (owner, 16 Dec 2026, the final
/// financial rules he set for the tests and forbade changing to make a test pass): an ordinary expense leaves the open
/// shift's drawer and never more cash than the drawer holds; the one personal path is the admin paying from his own
/// pocket, which is a venue expense and a payable owed to him and moves no cash; and the treasury is not a source for an
/// expense. The treasury option was the Known Product Gap he recorded on 16 Dec as blocking final financial acceptance.
///
/// These tests drive the real controller action against a real SQL Server scratch database, so the refusal and the two
/// allowed paths are measured as money that did or did not move, not as a returned value.
/// </summary>
public sealed class ExpensePaymentSourceSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public ExpensePaymentSourceSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    public Task InitializeAsync() => ScratchDb.EnterAsync();

    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    /// <summary>The signed-in admin the controller reads, so the test needs no HTTP pipeline to reach the rule.</summary>
    private sealed class SignedInAdmin : ICurrentUser
    {
        public SignedInAdmin(Guid userId) => UserId = userId;

        public Guid? UserId { get; }

        public bool IsAuthenticated => true;

        public bool IsAdmin => true;

        public bool IsStaff => false;
    }

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db)
        => new(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));

    private static ExpensesHandler ExpensesFor(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
            new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));

    private static ExpensesController ControllerFor(GHOSTDbContext db, Guid admin)
        => new(ExpensesFor(db), new ExpenseQueries(db), new SignedInAdmin(admin));

    /// <summary>The status and the two fields of the refusal body, read the way the screen reads them.</summary>
    private static (int Status, string? Error, string? Code) Read(IActionResult result)
    {
        if (result is not ObjectResult body)
            return (((StatusCodeResult)result).StatusCode, null, null);

        var json = JsonSerializer.Serialize(body.Value);
        using var document = JsonDocument.Parse(json);
        var error = document.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
        var code = document.RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
        return (body.StatusCode ?? 200, error, code);
    }

    /// <summary>
    /// The gap itself: a 300 expense sent with source Treasury used to be accepted and took 300 out of the treasury. It
    /// is refused now, and nothing is written - no expense row, no treasury draw, and the 1000 in the drawer is intact.
    /// </summary>
    [ScratchFact]
    public async Task An_expense_sent_from_the_treasury_is_refused_and_no_money_moves()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        await using var db = ScratchDb.NewContext();
        // The scratch database carries other tests' rows, so the treasury figure is measured as "did it move", not as a
        // number that happens to be right only on an empty database.
        var poolBefore = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
        var result = await ControllerFor(db, admin).Record(
            new ExpensesController.RecordExpenseRequest(
                "إيجار", 300m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, "CI: an expense from the treasury", null),
            CancellationToken.None);

        var (status, error, code) = Read(result);
        _output.WriteLine($"an expense of 300 sent from the treasury answered {status}: {error} [{code}]");

        Assert.Equal(400, status);
        Assert.Equal(
            "An expense is not paid from the treasury. It leaves the open shift's drawer, or the admin pays it from his own pocket and the venue owes it back to him.",
            error);
        Assert.Equal("ExpenseSourceTreasury", code);

        // Nothing was written: no expense row, no treasury draw, no cash movement, and the drawer still holds its 1000.
        Assert.Equal(0, await db.ExpenseEntries.CountAsync(e => e.CreatedById == admin));
        Assert.Equal(0, await db.Set<TreasuryDraw>().CountAsync(d => d.CollectedById == admin));
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        Assert.Equal(1000m, shift!.ExpectedCash);
        Assert.DoesNotContain(shift.CashTransactions, c => c.Type == CashTransactionType.Expense);
        var pool = await TreasuryFor(db).GetPoolAsync();
        Assert.True(pool.IsSuccess, pool.Error);
        Assert.Equal(poolBefore, pool.Value!.PoolTotal);
        _output.WriteLine($"after the refusal: drawer {shift.ExpectedCash}, treasury pool {poolBefore} -> {pool.Value.PoolTotal} (unmoved), expense rows 0, treasury draws 0");
    }

    /// <summary>The drawer path still works, and it is the one that moves cash: 1000 in, a 300 expense out, 700 left.</summary>
    [ScratchFact]
    public async Task An_expense_paid_from_the_drawer_leaves_700_of_the_1000_in_it()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        await using var db = ScratchDb.NewContext();
        var result = await ControllerFor(db, admin).Record(
            new ExpensesController.RecordExpenseRequest(
                "إيجار", 300m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, "CI: an expense from the drawer", null),
            CancellationToken.None);

        var (status, error, _) = Read(result);
        Assert.True(status == 201, error);

        var entry = await db.ExpenseEntries.SingleAsync(e => e.CreatedById == admin);
        Assert.Equal(300m, entry.Amount);
        Assert.Equal(MoneySource.Drawer, entry.Source);
        Assert.NotNull(entry.CashTransactionId);
        var movement = await db.CashTransactions.SingleAsync(c => c.Id == entry.CashTransactionId);
        Assert.Equal(CashTransactionType.Expense, movement.Type);
        Assert.Equal(CashDirection.Out, movement.Direction);
        Assert.Equal(300m, movement.Amount);
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        Assert.Equal(700m, shift!.ExpectedCash);
        _output.WriteLine($"an expense of 300 from the drawer: drawer 1000 -> {shift.ExpectedCash}, one Expense movement of {movement.Amount}");
    }

    /// <summary>
    /// The admin's own pocket: 300 recorded as an expense and as 300 the venue owes him, with no cash movement at all and
    /// the drawer still holding its 1000. This is the path his 16 Dec decision keeps, renamed, for the admin alone.
    /// </summary>
    [ScratchFact]
    public async Task An_expense_the_admin_paid_from_his_pocket_moves_no_cash_and_owes_him_300()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        await using var db = ScratchDb.NewContext();
        var result = await ControllerFor(db, admin).Record(
            new ExpensesController.RecordExpenseRequest(
                "صيانة وتصليح", 300m, DateTimeOffset.UtcNow, MoneySource.Outside, null, "CI: the admin paid it himself", null),
            CancellationToken.None);

        var (status, error, _) = Read(result);
        Assert.True(status == 201, error);

        var entry = await db.ExpenseEntries.SingleAsync(e => e.CreatedById == admin);
        Assert.Equal(300m, entry.Amount);
        Assert.Equal(MoneySource.Outside, entry.Source);
        Assert.Null(entry.CashTransactionId);

        var payable = await db.AdminPayables.SingleAsync(p => p.CreatedById == admin);
        Assert.Equal(300m, payable.Amount);
        Assert.Equal(0m, payable.SettledAmount);
        Assert.Equal(300m, payable.Remaining);
        Assert.Equal(entry.Id, payable.ExpenseEntryId);

        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        Assert.Equal(1000m, shift!.ExpectedCash);
        Assert.DoesNotContain(shift.CashTransactions, c => c.Type == CashTransactionType.Expense);
        _output.WriteLine($"300 paid from the admin's pocket: drawer still {shift.ExpectedCash}, payable {payable.Remaining}, no cash movement");
    }

    /// <summary>No source at all is still refused: the screen must ask, and the answer is never guessed for the admin.</summary>
    [ScratchFact]
    public async Task An_expense_with_no_source_chosen_is_refused()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        await using var db = ScratchDb.NewContext();
        var result = await ControllerFor(db, admin).Record(
            new ExpensesController.RecordExpenseRequest("إيجار", 300m, DateTimeOffset.UtcNow, null, null, null, null),
            CancellationToken.None);

        var (status, error, _) = Read(result);
        Assert.Equal(400, status);
        Assert.Equal("source is required.", error);
        Assert.Equal(0, await db.ExpenseEntries.CountAsync(e => e.CreatedById == admin));
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        Assert.Equal(1000m, shift!.ExpectedCash);
        _output.WriteLine($"no source chosen: {status} {error}, drawer still {shift.ExpectedCash}");
    }
}

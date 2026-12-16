using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Application.Expenses;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Two salary payments of the same month at the same moment, on a real SQL Server (CI scratch database only).
///
/// The guard reads what the month still owes and then writes. Two admins tapping "pay the full salary" together both read
/// the same remaining before either wrote, so both were recorded and the month was paid twice. The fix takes one
/// application lock per person and month around the guard and the write; the second payment then reads what the first
/// committed and is refused. Only a real server proves this - the in-memory provider has no transactions and no
/// application locks, so the same test there would pass without the lock existing.
/// </summary>
public sealed class SalaryMonthRaceSqlServerTests : IAsyncLifetime
{
    private static readonly DateOnly Month = new(2026, 11, 1);

    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static ExpensesHandler ExpensesFor(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
            new AdminPayableStore(db), treasury: null, queries: new ExpenseQueries(db),
            writeTransaction: new SqlWriteTransaction(db));

    [ScratchFact]
    public async Task Two_payments_of_the_same_salary_month_at_once_record_one_payment()
    {
        var admin = await ScratchDb.SeedUserAsync("salary_admin");
        var staff = await ScratchDb.SeedStaffRoleUserAsync("salary_staff");

        // The approved amount for this person and month. Both rows are unique to this test: the scratch database is shared
        // with the rest of the suite and only ever appended to.
        await using (var seed = ScratchDb.NewContext())
        {
            seed.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, Month, 3000m, admin));
            await seed.SaveChangesAsync();
        }

        // The paid instant is in December, so the row's month comes from the request and not from the clock.
        var paidOn = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        async Task<Result<ExpenseEntrySnapshot>> PayAsync(string key)
        {
            await using var db = ScratchDb.NewContext();
            return await ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, "مرتبات", 3000m, paidOn, MoneySource.Outside, staff, null, key, SalaryMonth: Month));
        }

        var results = await Task.WhenAll(PayAsync("salary-race-a"), PayAsync("salary-race-b"));

        Assert.Equal(1, results.Count(r => r.IsSuccess));

        await using var read = ScratchDb.NewContext();
        var rows = await read.ExpenseEntries.AsNoTracking()
            .Where(e => e.StaffUserId == staff && e.SalaryMonth == Month)
            .ToListAsync();
        Assert.Single(rows);                       // one payment, not two
        Assert.Equal(3000m, rows[0].Amount);
    }

    [ScratchFact]
    public async Task A_replayed_request_with_the_same_key_returns_the_first_row_and_writes_nothing_new()
    {
        // The unique index on (CreatedById, IdempotencyKey) already refused the second write; this proves the handler
        // answers with the row it already has instead of surfacing a database conflict to the screen.
        var admin = await ScratchDb.SeedUserAsync("salary_replay_admin");
        var staff = await ScratchDb.SeedStaffRoleUserAsync("salary_replay_staff");
        var key = "salary-replay-" + Guid.NewGuid().ToString("N")[..8];

        await using (var seed = ScratchDb.NewContext())
        {
            seed.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, Month, 5000m, admin));
            await seed.SaveChangesAsync();
        }

        var command = new RecordExpenseEntryCommand(
            admin, "مرتبات", 1200m, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero),
            MoneySource.Outside, staff, null, key, SalaryMonth: Month);

        Guid firstId;
        await using (var db = ScratchDb.NewContext())
        {
            var first = await ExpensesFor(db).RecordAsync(command);
            Assert.True(first.IsSuccess, first.Error);
            firstId = first.Value!.ExpenseId;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var replay = await ExpensesFor(db).RecordAsync(command);
            Assert.True(replay.IsSuccess, replay.Error);
            Assert.Equal(firstId, replay.Value!.ExpenseId);
        }

        await using var read = ScratchDb.NewContext();
        Assert.Equal(1, await read.ExpenseEntries.AsNoTracking().CountAsync(e => e.StaffUserId == staff && e.IdempotencyKey == key));
    }
}

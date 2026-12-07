using GHOST.Application.Expenses;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// A wage change must not reach a settled month, on a real SQL Server. The guard reads the salary ledger through EF and the
/// payment rows are real rows here, so this is the proof that the rule holds against the database and not only against the
/// in-memory fixture: the refusal writes nothing, the settled month keeps the wage it was paid on, and a later month is
/// still accepted.
///
/// Owner's decision, 7 Dec 2026.
/// </summary>
public sealed class SettledWageSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static WorkersHandler Handler(GHOSTDbContext db) => new(
        new WorkerStore(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new AttendanceStore(db),
        new ExpenseQueries(db));

    private static async Task<(Guid Admin, Guid Staff, Guid WorkerId)> WorldAsync(bool salaryPaidInDecember)
    {
        // The linked account must hold the Staff role: the salary ledger lists staff from the role join, so an account
        // without it has no ledger row and the guard would read "nothing paid" - a green test proving nothing.
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var staff = await ScratchDb.SeedStaffRoleUserAsync("settled");
        await using var db = ScratchDb.NewContext();
        var worker = Worker.Create("عامل " + Guid.NewGuid().ToString("N")[..6], admin, staff);
        db.Workers.Add(worker);
        if (salaryPaidInDecember)
            db.ExpenseEntries.Add(ExpenseEntry.Record("مرتبات", 3000m,
                new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(2)), MoneySource.Treasury, admin,
                staffUserId: staff));
        await db.SaveChangesAsync();
        return (admin, staff, worker.Id);
    }

    [ScratchFact]
    public async Task A_wage_dated_into_a_paid_month_is_refused_and_writes_nothing()
    {
        var (admin, _, workerId) = await WorldAsync(salaryPaidInDecember: true);

        await using (var db = ScratchDb.NewContext())
        {
            var result = await Handler(db).SetWageAsync(workerId, 5000m, "2026-12-01", admin);
            Assert.False(result.IsSuccess);
            Assert.Contains("already been paid", result.Error);
        }

        await using var check = ScratchDb.NewContext();
        Assert.Equal(0, await check.WorkerWages.CountAsync(w => w.WorkerId == workerId));
    }

    [ScratchFact]
    public async Task A_month_that_is_not_settled_still_takes_a_wage()
    {
        var (admin, _, workerId) = await WorldAsync(salaryPaidInDecember: false);

        await using (var db = ScratchDb.NewContext())
        {
            var result = await Handler(db).SetWageAsync(workerId, 5000m, "2027-03-01", admin);
            Assert.True(result.IsSuccess, result.Error);
        }

        await using var check = ScratchDb.NewContext();
        var wage = await check.WorkerWages.AsNoTracking().SingleAsync(w => w.WorkerId == workerId);
        Assert.Equal(5000m, wage.MonthlySalary);
        Assert.Equal(new DateOnly(2027, 3, 1), wage.EffectiveFrom);
    }
}

using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Workers;

/// <summary>
/// One person, one month, two screens. The salaries page subtracted the salary and advance entries from a monthly amount
/// that was never set (-5,030 remaining), while the workers page only knew about withdrawals on the worker card and said
/// 0. The rule is one: remaining = earned - everything the person took this month, and both screens read that money
/// from the same rows.
///
/// Hand numbers: no salary set, 5,030 paid as مرتبات. Both screens must answer -5,030.
/// </summary>
public sealed class SalariesAndWorkersAgreeTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Month = new(2026, 12, 1);
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.FromHours(2));

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<(GHOSTDbContext db, Guid staff)> WorldAsync(decimal paid)
    {
        var db = NewDb();
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "mohamed", FullName = "محمد روبي" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        db.Workers.Add(Worker.Create("محمد روبي", Admin, staff));
        if (paid > 0m)
        {
            db.ExpenseEntries.Add(ExpenseEntry.Record("مرتبات", paid,
                new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(2)), MoneySource.Outside, Admin,
                staffUserId: staff));
        }
        await db.SaveChangesAsync();
        return (db, staff);
    }

    private static WorkersHandler Workers(GHOSTDbContext db)
        => new(new WorkerStore(db), new ShiftRepository(db), new UnitOfWork(db), new NoAudit(), new AttendanceStore(db),
            new ExpenseQueries(db));

    [Fact]
    public async Task The_two_screens_report_the_same_remaining_for_the_same_person_and_month()
    {
        var (db, staff) = await WorldAsync(5030m);
        await using var _ = db;

        var salary = (await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Single(r => r.StaffUserId == staff);
        var worker = (await Workers(db).BalancesAsync("2026-12", Now)).Value!.Single(r => r.LinkedUserId == staff);

        Assert.Equal(-5030m, salary.Remaining);
        Assert.Equal(-5030m, worker.Balance);
        Assert.Equal(salary.Remaining, worker.Balance);
    }

    [Fact]
    public async Task A_month_with_nothing_paid_reports_zero_on_both()
    {
        var (db, staff) = await WorldAsync(0m);
        await using var _ = db;

        var salary = (await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Single(r => r.StaffUserId == staff);
        var worker = (await Workers(db).BalancesAsync("2026-12", Now)).Value!.Single(r => r.LinkedUserId == staff);

        Assert.Equal(0m, salary.Remaining);
        Assert.Equal(0m, worker.Balance);
    }

    [Fact]
    public async Task A_salary_set_on_the_salaries_page_is_the_salary_the_workers_page_shows()
    {
        var (db, staff) = await WorldAsync(0m);
        await using var _ = db;
        db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, Month, Admin));
        await db.SaveChangesAsync();

        var salary = (await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Single(r => r.StaffUserId == staff);
        var worker = (await Workers(db).BalancesAsync("2026-12", Now)).Value!.Single(r => r.LinkedUserId == staff);

        Assert.Equal(3000m, salary.MonthlyAmount);
        // The worker card used to show no salary at all and earn 0 from it.
        Assert.Equal(3000m, worker.MonthlySalary);
    }

    [Fact]
    public async Task A_wage_set_on_the_workers_page_is_the_salary_the_salaries_page_shows()
    {
        var (db, staff) = await WorldAsync(0m);
        await using var _ = db;
        var workerId = await db.Workers.Where(w => w.LinkedUserId == staff).Select(w => w.Id).SingleAsync();
        db.WorkerWages.Add(WorkerWage.Set(workerId, 2500m, Month, Admin));
        await db.SaveChangesAsync();

        var salary = (await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Single(r => r.StaffUserId == staff);
        var worker = (await Workers(db).BalancesAsync("2026-12", Now)).Value!.Single(r => r.LinkedUserId == staff);

        // The salaries page used to show 0 and a remaining of 0 while the worker card showed 2,500.
        Assert.Equal(2500m, salary.MonthlyAmount);
        Assert.Equal(2500m, worker.MonthlySalary);
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null) { }
    }
}

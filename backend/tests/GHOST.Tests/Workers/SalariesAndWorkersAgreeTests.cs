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
/// One person, one month, two screens. Both screens read the same money rows - the salary entries, the advances, the
/// staff takes and the drawer advances - so neither can miss a payment the other counted.
///
/// The two screens answer different questions on purpose (owner, 12 Dec 2026): the salaries page reports the remaining
/// of the APPROVED amount, and the worker card reports the balance of what the work EARNED. They agree only when the
/// approved amount and the earned amount are the same figure, and this file now states that instead of asserting the two
/// are always equal.
///
/// Hand numbers: no salary set, 5,030 paid as مرتبات. Both screens answer -5,030, because the approved amount is 0 and
/// the earned amount is 0. With 3,000 approved and a half month worked they differ: 2,500 against 1,000.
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
    public async Task With_no_salary_set_both_screens_report_the_same_money_taken()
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
    public async Task The_two_screens_report_different_figures_on_purpose_when_the_month_is_half_worked()
    {
        // The approved amount is 3,000 and one 12-hour shift earns 3,000 / 30 = 100. The salaries page reports what the
        // month still owes on the approved amount (2,500); the card reports what the work itself earned less what was
        // taken (100 - 500 = -400). This is the assertion the owner approved rewriting (12 Dec 2026): the two screens are
        // no longer required to print the same number, only to read the same rows.
        var (db, staff) = await WorldAsync(500m);
        await using var _ = db;
        db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, Month, Admin));
        var businessDay = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = businessDay.OpenShift(staff, 0m);
        db.BusinessDays.Add(businessDay);
        db.Shifts.Add(shift);
        var openedAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(2));
        db.Entry(shift).Property(nameof(Shift.OpenedAt)).CurrentValue = openedAt;
        db.Entry(shift).Property(nameof(Shift.ClosedAt)).CurrentValue = openedAt.AddHours(12);
        await db.SaveChangesAsync();

        var salary = (await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Single(r => r.StaffUserId == staff);
        var worker = (await Workers(db).BalancesAsync("2026-12", Now)).Value!.Single(r => r.LinkedUserId == staff);

        Assert.Equal(2500m, salary.Remaining);  // 3,000 approved - 500 paid
        Assert.Equal(-400m, worker.Balance);    // 100 earned (one 12-hour shift) - 500 taken
        Assert.NotEqual(salary.Remaining, worker.Balance);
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

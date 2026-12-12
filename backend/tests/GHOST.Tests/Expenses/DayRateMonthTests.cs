using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// Owner, 12 Dec 2026: the day-rate person's account is separate from the monthly one, the due is the days actually
/// worked times the day rate, and a day-rate month must not fall back to the monthly formula (which is what produced a
/// zero due and a negative remaining). The one thing he has not decided is what the days before the rate started are
/// worth; one setting answers it and both answers are exercised here.
///
/// Hand numbers: December, day rate 200 from 11/12, present every day from the 11th to the 20th (10 days). Day-rate part
/// is 10 x 200 = 2,000. Before the 11th the person has 5 shifts (60 open hours) and a monthly salary of 3,000, so the
/// monthly part would be 3,000 x 5 / 30 = 500.
/// </summary>
public sealed class DayRateMonthTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Month = new(2026, 12, 1);

    private static async Task<(GHOSTDbContext Db, Guid Staff, Guid WorkerId)> WorldAsync(bool withStaffAccount)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "عامل" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });

        var worker = Worker.Create("عامل", Admin, withStaffAccount ? staff : null);
        db.Workers.Add(worker);
        db.WorkerDayRates.Add(WorkerDayRate.Set(worker.Id, 200m, new DateOnly(2026, 12, 11), Admin));
        if (withStaffAccount)
        {
            // The monthly salary is only reachable for a person with a staff account (a term on the salaries page).
            db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, new DateOnly(2026, 10, 1), Admin));
            for (var day = 1; day <= 5; day++)
            {
                var businessDay = new BusinessDay(new DateOnly(2026, 12, day));
                var shift = businessDay.OpenShift(staff, 0m);
                db.BusinessDays.Add(businessDay);
                db.Shifts.Add(shift);
                var openedAt = new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.FromHours(2));
                db.Entry(shift).Property(nameof(Shift.OpenedAt)).CurrentValue = openedAt;
                db.Entry(shift).Property(nameof(Shift.ClosedAt)).CurrentValue = openedAt.AddHours(12);
            }
        }
        else
        {
            // A helper's days before the rate are the admin's own count for the month.
            db.WorkerMonthDays.Add(WorkerMonthDays.Create(worker.Id, Month, 5, Admin));
            db.WorkerWages.Add(WorkerWage.Set(worker.Id, 3000m, new DateOnly(2026, 10, 1), Admin));
        }

        for (var day = 11; day <= 20; day++)
            db.WorkerAttendance.Add(WorkerAttendance.Record(worker.Id, new DateOnly(2026, 12, day), WorkerAttendanceStatus.Present, Admin, null));

        await db.SaveChangesAsync();
        return (db, staff, worker.Id);
    }

    private static void SetPayDaysBeforeRate(GHOSTDbContext db, string value)
        => db.SystemSettings.Add(new SystemSetting(GHOST.Application.Settings.SettingsCatalog.PayDaysBeforeDayRate, value, Admin, DateTimeOffset.UtcNow));

    [Fact]
    public async Task The_due_is_the_days_worked_times_the_day_rate_and_the_month_is_not_run_on_the_monthly_formula()
    {
        var (db, staff, _) = await WorldAsync(withStaffAccount: true);
        await using var _db = db;
        SetPayDaysBeforeRate(db, "0");
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Where(r => r.StaffUserId == staff));

        Assert.Equal(2000m, row.Due);            // 10 days x 200, and nothing from the monthly formula
        Assert.Equal(2000m, row.MonthlyAmount);  // a day-rate month has no separate monthly figure: the rate is the agreement
        Assert.Equal(2000m, row.Remaining);
        Assert.Equal(0m, row.OverPaid);
    }

    [Fact]
    public async Task With_the_setting_on_the_days_before_the_rate_are_paid_on_the_monthly_formula()
    {
        var (db, staff, _) = await WorldAsync(withStaffAccount: true);
        await using var _db = db;
        SetPayDaysBeforeRate(db, "1");
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Where(r => r.StaffUserId == staff));

        Assert.Equal(2500m, row.Due);            // 2,000 day rate + 500 for the five 12-hour shifts before 11/12
        Assert.Equal(2500m, row.MonthlyAmount);
    }

    [Fact]
    public async Task A_helper_with_no_staff_account_reads_the_same_way()
    {
        var (db, _, workerId) = await WorldAsync(withStaffAccount: false);
        await using var _db = db;
        SetPayDaysBeforeRate(db, "0");
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Where(r => r.WorkerId == workerId));

        Assert.Equal(2000m, row.Due);
        Assert.Equal(2000m, row.MonthlyAmount);
    }

    [Fact]
    public async Task An_admin_approved_amount_for_the_month_still_wins_over_the_day_rate_total()
    {
        var (db, staff, _) = await WorldAsync(withStaffAccount: true);
        await using var _db = db;
        SetPayDaysBeforeRate(db, "0");
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, Month, 1800m, Admin));
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Where(r => r.StaffUserId == staff));

        Assert.Equal(2000m, row.Due);            // the work still earned 2,000
        Assert.Equal(1800m, row.MonthlyAmount);  // but the approved amount is the admin's own figure
        Assert.Equal(1800m, row.Remaining);
    }
}

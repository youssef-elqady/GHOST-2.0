using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// Owner, 12 Dec 2026: there is no day rate for an employee at all. A monthly salary the admin sets is enough, and the
/// day-rate field is only a calculator on the card. So one payroll path remains, and a person who still has a day-rate row
/// in the database reads exactly like everyone else: the approved amount is his monthly salary, and the due is the
/// control figure the work earned (approved / 30 x shifts).
///
/// Hand numbers: approved 3,000, one 12-hour shift = 3,000 / 30 = 100. A day rate of 200 on the same person changes
/// nothing.
/// </summary>
public sealed class PayrollOnePathTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Month = new(2026, 12, 1);

    private static async Task<(GHOSTDbContext Db, Guid Staff)> WorldAsync(bool withDayRate)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "عامل" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });

        var worker = Worker.Create("عامل", Admin, staff);
        db.Workers.Add(worker);
        db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, new DateOnly(2026, 10, 1), Admin));
        if (withDayRate)
            db.WorkerDayRates.Add(WorkerDayRate.Set(worker.Id, 200m, new DateOnly(2026, 12, 1), Admin));

        for (var day = 1; day <= 2; day++)
        {
            var businessDay = new BusinessDay(new DateOnly(2026, 12, day));
            var shift = businessDay.OpenShift(staff, 0m);
            db.BusinessDays.Add(businessDay);
            db.Shifts.Add(shift);
            var openedAt = new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.FromHours(2));
            db.Entry(shift).Property(nameof(Shift.OpenedAt)).CurrentValue = openedAt;
            db.Entry(shift).Property(nameof(Shift.ClosedAt)).CurrentValue = openedAt.AddHours(12);
        }

        await db.SaveChangesAsync();
        return (db, staff);
    }

    [Fact]
    public async Task A_day_rate_on_the_card_does_not_change_what_the_month_earned()
    {
        var withRate = await WorldAsync(withDayRate: true);
        await using var _a = withRate.Db;
        var withoutRate = await WorldAsync(withDayRate: false);
        await using var _b = withoutRate.Db;

        var withRateRow = Assert.Single((await new ExpenseQueries(withRate.Db).GetSalariesAsync(Month)).Items.Where(r => r.StaffUserId == withRate.Staff));
        var withoutRateRow = Assert.Single((await new ExpenseQueries(withoutRate.Db).GetSalariesAsync(Month)).Items.Where(r => r.StaffUserId == withoutRate.Staff));

        Assert.Equal(3000m, withRateRow.MonthlyAmount);   // the approved amount is the monthly salary, not days x rate
        Assert.Equal(200m, withRateRow.Due);              // two 12-hour shifts: 3,000 / 30 x 2
        Assert.Equal(withoutRateRow.Due, withRateRow.Due);
        Assert.Equal(withoutRateRow.Remaining, withRateRow.Remaining);
    }

    [Fact]
    public async Task The_approved_amount_for_the_month_is_what_the_money_moves_against()
    {
        var (db, staff) = await WorldAsync(withDayRate: true);
        await using var _db = db;
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, Month, 2800m, Admin));
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Where(r => r.StaffUserId == staff));

        Assert.Equal(2800m, row.MonthlyAmount);
        Assert.Equal(186.67m, row.Due);   // 2,800 / 30 x 2 shifts: the control figure, untouched by the approved amount
        Assert.Equal(2800m, row.Remaining);
    }

    [Fact]
    public async Task A_helper_with_no_staff_account_earns_by_the_admin_day_count_against_the_monthly_wage()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        await using var _db = db;
        var worker = Worker.Create("مساعد", Admin, null);
        db.Workers.Add(worker);
        db.WorkerWages.Add(WorkerWage.Set(worker.Id, 3000m, new DateOnly(2026, 10, 1), Admin));
        db.WorkerMonthDays.Add(WorkerMonthDays.Create(worker.Id, Month, 15, Admin));
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items.Where(r => r.WorkerId == worker.Id));

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(1500m, row.Due);       // 3,000 / 30 x 15 days: the control figure
        Assert.Equal(3000m, row.Remaining); // the approved amount (the wage) is what the month still owes
    }
}

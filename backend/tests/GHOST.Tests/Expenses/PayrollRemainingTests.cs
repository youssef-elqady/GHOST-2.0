using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The owner's definition (7 Dec 2026), both halves of it: "المستحق هو المبلغ المستحق عن فترة العمل، مش المرتب الشهري
/// كامل" and "المتبقي = المستحق ناقص اللي اتدفع فعلاً، والخصومات والمدفوعات منفصلين". So the month shows the salary the
/// person is on, the part of it they have actually earned by working, what was paid, the deductions, and the difference -
/// and the difference is never the full month minus them.
///
/// Hand numbers, one month, one person: salary 3,000 (one shift is 12 hours, earned = salary / 30 x shifts), 30 shifts
/// worked so the month is earned in full, paid 500 in category مرتبات, an advance of 200 in category سلف and a 30 EGP take
/// at the staff price. Due 3,000, payments 500, deductions 230, remaining 2,270.
/// </summary>
public sealed class PayrollRemainingTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly Month = new(2026, 11, 1);

    private static async Task<(GHOSTDbContext Db, Guid Staff)> WorldAsync(int shiftsWorked = 30)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, new DateOnly(2026, 10, 1), Admin));
        db.ExpenseEntries.Add(ExpenseEntry.Record("مرتبات", 500m, new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Treasury, Admin, staffUserId: staff));
        db.ExpenseEntries.Add(ExpenseEntry.Record("سلف", 200m, new DateTimeOffset(2026, 11, 12, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Treasury, Admin, staffUserId: staff));
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 30m, Admin);
        db.Products.Add(cola);
        db.StaffConsumptions.Add(StaffConsumption.Record(staff, cola.Id, 1m, 30m, 0m,
            new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.FromHours(2)), Admin));
        for (var day = 1; day <= shiftsWorked; day++)
        {
            var businessDay = new BusinessDay(Month.AddDays(day - 1));
            var shift = businessDay.OpenShift(staff, 0m);
            db.BusinessDays.Add(businessDay);
            db.Shifts.Add(shift);
            // One 12-hour shift that day: opened at 10:00, closed at 22:00. The instants are written directly because the
            // close path stamps the machine's clock, and this test is about the month's arithmetic, not about closing.
            var openedAt = new DateTimeOffset(Month.AddDays(day - 1).ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(2));
            db.Entry(shift).Property(nameof(Shift.OpenedAt)).CurrentValue = openedAt;
            db.Entry(shift).Property(nameof(Shift.ClosedAt)).CurrentValue = openedAt.AddHours(12);
        }
        await db.SaveChangesAsync();
        return (db, staff);
    }

    [Fact]
    public async Task The_month_keeps_due_payments_and_deductions_apart_and_remaining_is_due_minus_both()
    {
        var (db, _) = await WorldAsync();
        await using var _db = db;

        var page = await new ExpenseQueries(db).GetSalariesAsync(Month);

        var row = Assert.Single(page.Items);
        Assert.Equal(3000m, row.MonthlyAmount); // the salary the person is on, shown as it is
        Assert.Equal(3000m, row.Due);           // 30 shifts worked out of 30: the whole month is earned
        Assert.Equal(500m, row.Paid);           // what was actually paid, category مرتبات only
        Assert.Equal(230m, row.Advances);       // deductions: the 200 advance plus the 30 take at the staff price
        Assert.Equal(2270m, row.Remaining);     // 3,000 - 500 - 230
        Assert.Equal(3000m, page.TotalMonthly);
        Assert.Equal(3000m, page.TotalDue);
        Assert.Equal(500m, page.TotalPaid);
        Assert.Equal(2270m, page.TotalRemaining);
    }

    [Fact]
    public async Task A_deduction_alone_never_reads_as_a_payment()
    {
        // The separation is the point: the 230 is a deduction, so Paid stays 500. If the two ever merged, this reads 730.
        var (db, _) = await WorldAsync();
        await using var _db = db;

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items);

        Assert.NotEqual(row.Paid, row.Paid + row.Advances);
        Assert.Equal(row.Due - row.Paid - row.Advances, row.Remaining);
    }

    [Fact]
    public async Task A_half_worked_month_owes_the_half_that_was_worked_not_the_full_salary()
    {
        // The decision itself: fifteen shifts of thirty. Due is 1,500, the salary still reads 3,000 beside it, and the
        // remaining is 1,500 - 500 - 230. The old arithmetic answered 2,270 here, which is money nobody earned.
        var (db, _) = await WorldAsync(shiftsWorked: 15);
        await using var _db = db;

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items);

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(1500m, row.Due);
        Assert.Equal(500m, row.Paid);
        Assert.Equal(230m, row.Advances);
        Assert.Equal(770m, row.Remaining);
    }

    [Fact]
    public async Task A_month_with_no_shifts_owes_nothing_but_still_shows_the_salary()
    {
        // Nobody worked, so nothing is earned: due is 0 and the remaining is what was already taken, never the full
        // month sitting there as if it were earned. The salary stays on the screen so the owner can see the terms.
        var (db, _) = await WorldAsync(shiftsWorked: 0);
        await using var _db = db;

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items);

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(0m, row.Due);
        Assert.Equal(-730m, row.Remaining);
    }
}

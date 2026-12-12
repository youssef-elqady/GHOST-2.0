using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The owner's payroll policy (12 Dec 2026), the seven points he wrote: the system computes the real due from work and
/// attendance, the due is shown as a control figure, the admin pays what he decides, no deduction is forced because the
/// due is below the approved amount, no advance or debt is created from the difference, every payment is classified, and
/// "the remaining is computed from the approved amount for disbursement, not from the computed due".
///
/// This replaces the 7 Dec rule (remaining = due - paid - deductions). The due keeps its own meaning and stays on screen;
/// it no longer decides what is owed.
///
/// Hand numbers, one month, one person: approved 3,000 (one shift is 12 hours, earned = approved / 30 x shifts), paid 500
/// in category مرتبات, an advance of 200 in category سلف and a 30 EGP take at the staff price. Deductions 230. With 30
/// shifts the due is 3,000; with 15 it is 1,500; with none it is 0. The remaining is 3,000 - 500 - 230 in all three.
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
    public async Task The_month_keeps_due_payments_and_deductions_apart_and_remaining_is_the_approved_amount_minus_both()
    {
        var (db, _) = await WorldAsync();
        await using var _db = db;

        var page = await new ExpenseQueries(db).GetSalariesAsync(Month);

        var row = Assert.Single(page.Items);
        Assert.Equal(3000m, row.MonthlyAmount); // the salary the person is on, shown as it is
        Assert.Equal(3000m, row.Due);           // 30 shifts worked out of 30: the whole month is earned
        Assert.Equal(500m, row.Paid);           // what was actually paid, category مرتبات only
        Assert.Equal(230m, row.Advances);       // deductions: the 200 advance plus the 30 take at the staff price
        Assert.Equal(2270m, row.Remaining);     // 3,000 - 500 - 230, the approved amount
        Assert.Equal(0m, row.OverPaid);         // nothing went past the approved amount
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
        Assert.Equal(row.MonthlyAmount - row.Paid - row.Advances, row.Remaining);
    }

    [Fact]
    public async Task A_half_worked_month_still_owes_the_approved_amount_and_the_due_is_beside_it_as_a_control()
    {
        // Owner, 12 Dec 2026: no deduction merely because the work earned less than the approved amount. Fifteen shifts
        // of thirty: the due is 1,500 and the remaining is 3,000 - 500 - 230 = 2,270. The 7 Dec rule answered 770 here,
        // and that is the rule he replaced.
        var (db, _) = await WorldAsync(shiftsWorked: 15);
        await using var _db = db;

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items);

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(1500m, row.Due);
        Assert.Equal(500m, row.Paid);
        Assert.Equal(230m, row.Advances);
        Assert.Equal(2270m, row.Remaining);
        Assert.Equal(0m, row.OverPaid);
    }

    [Fact]
    public async Task A_month_with_no_shifts_shows_the_approved_amount_less_what_was_taken()
    {
        // Nobody worked, so the due is 0 - a control figure only. What the month still owes is the approved amount less
        // what the person already took: 3,000 - 500 paid - 230 deductions = 2,270. The 7 Dec rule read -730 here.
        var (db, _) = await WorldAsync(shiftsWorked: 0);
        await using var _db = db;

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items);

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(0m, row.Due);
        Assert.Equal(2270m, row.Remaining);
    }

    [Fact]
    public async Task Paying_past_the_approved_amount_is_surfaced_as_over_paid_and_never_as_a_debt()
    {
        // Owner, 12 Dec 2026: the admin may pay more than the approved amount; the system warns and records an ordinary
        // salary payment. Nothing turns into an advance or a debt, so the row reports the excess instead of hiding it.
        var (db, staff) = await WorldAsync();
        await using var _db = db;
        db.ExpenseEntries.Add(ExpenseEntry.Record("مرتبات", 2900m, new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Treasury, Admin, staffUserId: staff));
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(Month)).Items);

        Assert.Equal(3000m, row.MonthlyAmount);
        Assert.Equal(3400m, row.Paid);            // 500 + 2,900
        Assert.Equal(230m, row.Advances);
        Assert.Equal(-630m, row.Remaining);       // 3,000 - 3,400 - 230
        Assert.Equal(630m, row.OverPaid);         // the part past the approved amount, reported as paid
        Assert.Empty(db.WorkerWithdrawals);       // no advance was created from the difference
        Assert.Empty(db.Set<ManualDebt>());             // and no debt either
    }
}

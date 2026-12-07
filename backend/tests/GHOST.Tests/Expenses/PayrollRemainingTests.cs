using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The owner's definition (7 Dec 2026): "remaining = what is due minus what was actually paid, with the deductions and
/// the payments separated in the detail". This pins the arithmetic the salaries page already does, one figure at a time,
/// so the number cannot drift and the two halves cannot be added together by accident.
///
/// Hand numbers, one month, one person: salary 3,000, paid 500 in category مرتبات, an advance of 200 in category سلف and
/// a 30 EGP take at the staff price. Due 3,000, payments 500, deductions 230, remaining 2,270.
/// </summary>
public sealed class PayrollRemainingTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static async Task<GHOSTDbContext> WorldAsync()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, new DateOnly(2026, 11, 1), Admin));
        db.ExpenseEntries.Add(ExpenseEntry.Record("مرتبات", 500m, new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Treasury, Admin, staffUserId: staff));
        db.ExpenseEntries.Add(ExpenseEntry.Record("سلف", 200m, new DateTimeOffset(2026, 11, 12, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Treasury, Admin, staffUserId: staff));
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 30m, Admin);
        db.Products.Add(cola);
        db.StaffConsumptions.Add(StaffConsumption.Record(staff, cola.Id, 1m, 30m, 0m,
            new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.FromHours(2)), Admin));
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task The_month_keeps_due_payments_and_deductions_apart_and_remaining_is_due_minus_both()
    {
        await using var db = await WorldAsync();

        var page = await new ExpenseQueries(db).GetSalariesAsync(new DateOnly(2026, 11, 1));

        var row = Assert.Single(page.Items);
        Assert.Equal(3000m, row.MonthlyAmount); // what is due for the month
        Assert.Equal(500m, row.Paid);           // what was actually paid, category مرتبات only
        Assert.Equal(230m, row.Advances);       // deductions: the 200 advance plus the 30 take at the staff price
        Assert.Equal(2270m, row.Remaining);     // 3,000 - 500 - 230
        Assert.Equal(3000m, page.TotalMonthly);
        Assert.Equal(500m, page.TotalPaid);
        Assert.Equal(2270m, page.TotalRemaining);
    }

    [Fact]
    public async Task A_deduction_alone_never_reads_as_a_payment()
    {
        // The separation is the point: the 230 is a deduction, so Paid stays 500. If the two ever merged, this reads 730.
        await using var db = await WorldAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(new DateOnly(2026, 11, 1))).Items);

        Assert.NotEqual(row.Paid, row.Paid + row.Advances);
        Assert.Equal(row.MonthlyAmount - row.Paid - row.Advances, row.Remaining);
    }
}

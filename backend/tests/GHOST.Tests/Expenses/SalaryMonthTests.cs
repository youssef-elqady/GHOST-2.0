using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The salary month is the venue's month, not a UTC one. A take at 00:30 on the 1st in Cairo is 22:30 UTC on the last
/// day of the previous month, so a month built in UTC put the first hour of every month into the month before it.
///
/// Hand numbers: one 30 EGP staff take at 2026-11-01 00:30 Cairo (2026-10-31T22:30Z) belongs to November and to
/// November only.
/// </summary>
public sealed class SalaryMonthTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<GHOSTDbContext> WorldAsync()
    {
        var db = NewDb();
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 30m, Admin);
        db.Products.Add(cola);
        // 2026-11-01 00:30 on the venue clock.
        db.StaffConsumptions.Add(StaffConsumption.Record(staff, cola.Id, 1m, 30m, 0m,
            new DateTimeOffset(2026, 10, 31, 22, 30, 0, TimeSpan.Zero), Admin));
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task A_take_just_after_midnight_on_the_first_belongs_to_that_month()
    {
        await using var db = await WorldAsync();

        var page = await new ExpenseQueries(db).GetSalariesAsync(new DateOnly(2026, 11, 1));

        var row = Assert.Single(page.Items);
        Assert.Equal(30m, row.Advances);
    }

    [Fact]
    public async Task The_same_take_is_not_counted_in_the_month_before()
    {
        await using var db = await WorldAsync();

        var page = await new ExpenseQueries(db).GetSalariesAsync(new DateOnly(2026, 10, 1));

        var row = Assert.Single(page.Items);
        Assert.Equal(0m, row.Advances);
    }
}

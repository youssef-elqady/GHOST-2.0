using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The consumption list is capped at a thousand rows for the screen, but its totals are money. Summing the capped page
/// meant a month with more than a thousand takes reported less than was actually charged to staff, and the figure went
/// wrong exactly in the busiest month.
///
/// Hand numbers: 1001 takes at 10 EGP with a cost of 3 each. The list shows 1000 rows; the totals must be 10010 and
/// 3003, not 10000 and 3000.
/// </summary>
public sealed class ConsumptionTotalsTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    [Fact]
    public async Task The_totals_cover_the_whole_period_even_when_the_list_is_capped()
    {
        await using var db = NewDb();
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 10m, Admin);
        db.Products.Add(cola);
        var start = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 1001; i++)
            db.StaffConsumptions.Add(StaffConsumption.Record(staff, cola.Id, 1m, 10m, 3m, start.AddMinutes(i), Admin));
        await db.SaveChangesAsync();

        var page = await new ExpenseQueries(db).GetConsumptionsAsync(start.AddDays(-1), start.AddDays(1), null);

        Assert.Equal(1000, page.Items.Count);
        Assert.Equal(10010m, page.Total);
        Assert.Equal(3003m, page.TotalCost);
    }

    [Fact]
    public async Task A_reversed_take_is_netted_out_of_the_totals()
    {
        await using var db = NewDb();
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 10m, Admin);
        db.Products.Add(cola);
        // The reversal is stamped now, so both rows have to sit in the same window for the pair to cancel.
        var at = DateTimeOffset.UtcNow;
        var taken = StaffConsumption.Record(staff, cola.Id, 2m, 10m, 3m, at, Admin);
        db.StaffConsumptions.Add(taken);
        db.StaffConsumptions.Add(StaffConsumption.Reverse(taken, Admin, "خطأ"));
        await db.SaveChangesAsync();

        var page = await new ExpenseQueries(db).GetConsumptionsAsync(at.AddDays(-1), at.AddDays(1), null);

        Assert.Equal(0m, page.Total);
        Assert.Equal(0m, page.TotalCost);
    }
}

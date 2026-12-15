using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The expense screen shows a capped page, but the totals on it are money: what the period cost, split by the three
/// places it left from, and per category. Summing the capped page meant a month with more than two thousand entries
/// reported less than was actually spent, and it went wrong exactly in the busiest month (15 Dec 2026).
///
/// Hand numbers: 2002 entries of 10 EGP - 1001 from the drawer, 1000 from the treasury, and one paid from outside.
/// The page shows 2000 rows; the total must be 20020, the drawer 10010, the treasury 10000, and outside 10.
/// </summary>
public sealed class ExpenseListTotalsTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    [Fact]
    public async Task The_totals_and_the_category_rows_cover_the_whole_period_even_when_the_list_is_capped()
    {
        await using var db = NewDb();
        var start = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        // A drawer expense is tied to the shift it was paid out of, so the drawer rows need one.
        var shift = new BusinessDay(new DateOnly(2026, 11, 1)).OpenShift(Guid.NewGuid(), 100m);
        for (var i = 0; i < 1001; i++)
            db.ExpenseEntries.Add(ExpenseEntry.Record("إيجار", 10m, start.AddMinutes(i), MoneySource.Drawer, Admin, shiftId: shift.Id));
        for (var i = 0; i < 1000; i++)
            db.ExpenseEntries.Add(ExpenseEntry.Record("كهرباء", 10m, start.AddMinutes(i), MoneySource.Treasury, Admin));
        db.ExpenseEntries.Add(ExpenseEntry.Record("صيانة", 10m, start.AddDays(1), MoneySource.Outside, Admin));
        await db.SaveChangesAsync();

        var page = await new ExpenseQueries(db).ListAsync(start.AddDays(-1), start.AddDays(3));

        // The list is the screen's page; the money is the whole period.
        Assert.Equal(2000, page.Items.Count);
        Assert.Equal(20020m, page.Total);
        // The three places money can leave, each named as itself, adding up to the total.
        Assert.Equal(10010m, page.DrawerTotal);
        Assert.Equal(10000m, page.TreasuryTotal);
        Assert.Equal(10m, page.OutsideTotal);
        Assert.Equal(page.Total, page.DrawerTotal + page.TreasuryTotal + page.OutsideTotal);
        // The category rows are totals too.
        Assert.Equal(20020m, page.ByCategory.Sum(c => c.Amount));
        Assert.Equal(1001, page.ByCategory.Single(c => c.Category == "إيجار").Count);
    }

    [Fact]
    public async Task An_expense_paid_from_the_treasury_is_not_reported_as_paid_from_outside()
    {
        await using var db = NewDb();
        var start = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        db.ExpenseEntries.Add(ExpenseEntry.Record("كهرباء", 250m, start, MoneySource.Treasury, Admin));
        db.ExpenseEntries.Add(ExpenseEntry.Record("إيجار", 100m, start, MoneySource.Outside, Admin));
        await db.SaveChangesAsync();

        var page = await new ExpenseQueries(db).ListAsync(start.AddDays(-1), start.AddDays(1));

        var treasury = page.Items.Single(i => i.Category == "كهرباء");
        Assert.Equal("Treasury", treasury.Source);
        Assert.Equal(250m, page.TreasuryTotal);
        Assert.Equal(100m, page.OutsideTotal);
    }
}

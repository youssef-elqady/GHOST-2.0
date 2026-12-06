using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

public sealed class ExpenseSpreadReportTests
{
    [Fact]
    public async Task Spread_preview_replaces_the_full_bill_with_its_share_not_the_other_way_round()
    {
        var options = new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        await using var db = new GHOSTDbContext(options);
        db.ExpenseEntries.Add(ExpenseEntry.Record("Electricity", 600m,
            new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Outside, Guid.NewGuid(), coveredMonths: 3));
        await db.SaveChangesAsync();

        var report = await new ReportQueries(db).GetProfitAsync(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)),
            new DateTimeOffset(2026, 1, 31, 23, 0, 0, TimeSpan.FromHours(2)));

        Assert.Equal(-600m, report.Statement.NetProfit);
        Assert.NotNull(report.Spread);
        Assert.Equal(200m, report.Spread.AllocatedForPeriod);
        Assert.Equal(600m, report.Spread.SpreadBillsCountedInPeriod);
        Assert.Equal(-200m, report.Spread.AdjustedNetApprox);
    }
    [Fact]
    public async Task A_January_report_ending_at_February_midnight_allocates_only_January()
    {
        await using var db = NewDatabase();
        db.ExpenseEntries.Add(Bill());
        await db.SaveChangesAsync();
        var report = await new ReportQueries(db).GetProfitAsync(
            At(1, 1), At(2, 1));
        Assert.Equal(200m, report.Spread!.AllocatedForPeriod);
        Assert.Equal(-200m, report.Spread.AdjustedNetApprox);
    }

    [Fact]
    public async Task A_bill_paid_before_the_exact_range_is_not_added_back_to_profit()
    {
        await using var db = NewDatabase();
        db.ExpenseEntries.Add(Bill());
        await db.SaveChangesAsync();
        var report = await new ReportQueries(db).GetProfitAsync(
            At(1, 15, 18), At(1, 16));
        Assert.Equal(0m, report.Statement.OperatingExpenses);
        Assert.Equal(0m, report.Spread!.SpreadBillsCountedInPeriod);
        Assert.Equal(-200m, report.Spread.AdjustedNetApprox);
    }

    private static GHOSTDbContext NewDatabase() => new(
        new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static DateTimeOffset At(int month, int day, int hour = 0)
        => new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(2));

    private static ExpenseEntry Bill() => ExpenseEntry.Record("Electricity", 600m,
        At(1, 15, 12), MoneySource.Outside, Guid.NewGuid(), coveredMonths: 3);
}

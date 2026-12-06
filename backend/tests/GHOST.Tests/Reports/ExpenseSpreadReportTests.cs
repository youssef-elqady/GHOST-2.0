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
}

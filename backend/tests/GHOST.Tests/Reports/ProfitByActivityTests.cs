using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// Profit by activity (his Dec 1 spec: games split single / multi, movies, products; revenue, direct cost,
/// net profit, margin, month by month). A billed gaming line is split across play types by raw billed cost so the
/// parts sum to the invoice line exactly - never a rounded drift against the cash the drawer actually saw.
/// </summary>
public sealed class ProfitByActivityTests
{
    [Fact]
    public void AllocateGamingLine_SplitsByRawBilledCost_AndThePartsSumToTheLineExactly()
    {
        // 10 min Single at 31/h (raw 5.1667) + 20 min Movie at 77/h (raw 25.6667): the invoice bills ceil(30.8333) = 31.
        var parts = ActivityProfitMath.AllocateGamingLine(31m, new[]
        {
            new ActivityProfitMath.GamingSlice("Single", TimeSpan.FromMinutes(10).Ticks, 31m),
            new ActivityProfitMath.GamingSlice("Movie", TimeSpan.FromMinutes(20).Ticks, 77m),
        });

        Assert.Equal(31m, parts.Sum(p => p.Amount));
        Assert.Equal(5.19m, parts.Single(p => p.PlayType == "Single").Amount);
        Assert.Equal(25.81m, parts.Single(p => p.PlayType == "Movie").Amount);
    }

    [Fact]
    public void AllocateGamingLine_OneType_GetsTheWholeLine()
    {
        var parts = ActivityProfitMath.AllocateGamingLine(60m, new[]
        {
            new ActivityProfitMath.GamingSlice("Multi", TimeSpan.FromHours(1).Ticks, 60m),
        });

        Assert.Equal(60m, Assert.Single(parts).Amount);
        Assert.Equal("Multi", parts[0].PlayType);
    }

    [Fact]
    public void AllocateGamingLine_ZeroLine_StaysZero()
    {
        var parts = ActivityProfitMath.AllocateGamingLine(0m, new[]
        {
            new ActivityProfitMath.GamingSlice("Single", TimeSpan.FromSeconds(20).Ticks, 60m),
        });

        Assert.Equal(0m, parts.Sum(p => p.Amount));
    }

    [Fact]
    public async Task ProfitByActivity_SplitsGamingIntoPlayTypes_AndProductsCarryTheirCost()
    {
        var name = Guid.NewGuid().ToString("N");
        var staff = Guid.NewGuid();
        var day = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = day.OpenShift(staff, 100m);

        await using (var db = NewDb(name))
        {
            db.Shifts.Add(shift);

            // 30 min Single at 60/h (raw 30) switched to 15 min Movie at 120/h (raw 30): the line bills ceil(60) = 60.
            var session = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
            session.ChangePlayType(PlayType.Movie, 120m);
            var now = DateTimeOffset.UtcNow;
            var first = session.Segments.OrderBy(s => s.StartedAt).First();
            var second = session.Segments.OrderBy(s => s.StartedAt).Last();
            SetSegment(first, now.AddMinutes(-45), now.AddMinutes(-15));
            SetSegment(second, now.AddMinutes(-15), now);
            session.CompleteSession(shift.Id);
            db.Sessions.Add(session);

            var product = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 25m, staff);
            product.ApplyMovement(StockMovementType.Purchase, 10m, staff, "رصيد اختبار", unitCost: 10m);
            db.Products.Add(product);
            await db.SaveChangesAsync();

            db.Sales.Add(Sale.CheckoutCash(
                shift, staff, "GS-2026-91001",
                new[] { new Sale.ProductLine(product, 2m, 10m) },
                new Sale.GamingLine(session, "جلسة"),
                null, "k-activity-1"));
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(name);
        var rows = await new ReportQueries(read).GetProfitByActivityAsync(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        var single = Assert.Single(rows, r => r.Activity == "Single");
        var movie = Assert.Single(rows, r => r.Activity == "Movie");
        Assert.Equal(30m, single.Revenue);
        Assert.Equal(30m, movie.Revenue);
        Assert.Equal(60m, single.Revenue + movie.Revenue); // the invoice gaming line, no drift
        Assert.Equal(0m, single.DirectCost);

        var products = Assert.Single(rows, r => r.Activity == "Products");
        Assert.Equal(50m, products.Revenue);
        Assert.Equal(20m, products.DirectCost);
        Assert.Equal(30m, products.GrossProfit);
        Assert.Equal(60m, products.MarginPercent);

        Assert.All(rows, r => Assert.Equal(
            TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, GHOST.Application.Common.VenueClock.Zone).ToString("yyyy-MM"),
            r.Month));
    }

    private static GHOSTDbContext NewDb(string name)
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);

    private static void SetSegment(SessionSegment segment, DateTimeOffset start, DateTimeOffset end)
    {
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.StartedAt))!.SetValue(segment, start);
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.EndedAt))!.SetValue(segment, end);
    }
}

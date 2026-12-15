using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The daily series on a day that carried a discount. The two activity figures are the item lines, which carry the
/// prices before the discount, while the day's revenue is what the venue recorded. Unless the discount is its own
/// figure on the row, anyone adding the two activity columns gets more than the revenue next to them and cannot tell
/// why (15 Dec 2026).
/// The fixture is the venue's own shape: play time 40, products 820, discount 20, invoice total 840.
/// </summary>
public sealed class DailyRevenueDiscountTests
{
    [Fact]
    public async Task A_day_with_a_discount_carries_the_discount_so_the_columns_add_up()
    {
        var admin = Guid.NewGuid();
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 12, 4)).OpenShift(staff, 100m);

        var session = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 40m);
        var now = DateTimeOffset.UtcNow;
        SetSegment(session.Segments.OrderBy(s => s.StartedAt).Single(), now.AddMinutes(-60), now);
        session.CompleteSession(shift.Id);

        var product = Product.CreateActive("سناكس", null, null, "سناكس", "قطعة", 82m, admin);
        product.ApplyMovement(StockMovementType.Purchase, 10m, admin, "رصيد", unitCost: 40m);

        var sale = Sale.CheckoutCash(
            shift, staff, "GS-2026-92002",
            new[] { new Sale.ProductLine(product, 10m) },
            new Sale.GamingLine(session, "جلسة"),
            new Sale.DiscountInput(DiscountType.Fixed, 20m, "عميل دائم", admin),
            "k-discount-daily-1");

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(shift);
        db.Sessions.Add(session);
        db.Products.Add(product);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var rows = await new ReportQueries(db).GetDailySeriesAsync(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), TimeSpan.Zero, default, TimeZoneInfo.Utc);

        var row = Assert.Single(rows);
        // What the item lines read: before the discount.
        Assert.Equal(40m, row.GamingRevenue);
        Assert.Equal(820m, row.ProductRevenue);
        // The row that explains the difference, and what was actually recorded.
        Assert.Equal(20m, row.Discounts);
        Assert.Equal(840m, row.Revenue);
        // The columns on the day now add up.
        Assert.Equal(row.Revenue, row.GamingRevenue + row.ProductRevenue - row.Discounts);
    }

    private static void SetSegment(SessionSegment segment, DateTimeOffset start, DateTimeOffset end)
    {
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.StartedAt))!.SetValue(segment, start);
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.EndedAt))!.SetValue(segment, end);
    }
}

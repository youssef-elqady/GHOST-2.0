using GHOST.Application.Common;
using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The daily money series is grouped by the venue's business day, not by the calendar date. A drink sold at 00:30 in a
/// shift that opened at 20:00 belongs to the day the shift opened in - the same day collections, reconciliation and the
/// shift's own totals use. The three boundaries that can drift: midnight inside one shift, two business days in one
/// window, and a sale whose shift has no business day behind it.
/// </summary>
public sealed class DailySeriesBusinessDayTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly TimeZoneInfo Cairo = VenueClock.Zone;

    // Cairo is UTC+2 in December, so 20:00 local is 18:00Z.
    private static readonly DateTimeOffset WindowFrom = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowTo = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_sale_after_midnight_counts_on_the_day_its_shift_opened()
    {
        var name = Guid.NewGuid().ToString("N");
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        var shift = day.OpenShift(Staff, 100m);

        await using (var db = NewDb(name))
        {
            db.BusinessDays.Add(day);
            db.Shifts.Add(shift);
            var product = await StockedProductAsync(db);
            AddSale(db, shift, product, "GS-2026-92001", new DateTimeOffset(2026, 12, 3, 20, 30, 0, TimeSpan.FromHours(2)));
            AddSale(db, shift, product, "GS-2026-92002", new DateTimeOffset(2026, 12, 4, 0, 30, 0, TimeSpan.FromHours(2)));
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(name);
        var rows = await new ReportQueries(read).GetDailySeriesAsync(WindowFrom, WindowTo, TimeSpan.FromHours(2), default, Cairo);

        var row = Assert.Single(rows);
        Assert.Equal(new DateOnly(2026, 12, 3), row.Date);
        Assert.Equal(2, row.Invoices);
        Assert.Equal(50m, row.Revenue);
    }

    [Fact]
    public async Task Two_business_days_in_one_window_stay_two_rows_in_date_order()
    {
        var name = Guid.NewGuid().ToString("N");
        var firstDay = new BusinessDay(new DateOnly(2026, 12, 2));
        var firstShift = firstDay.OpenShift(Staff, 100m);
        var secondDay = new BusinessDay(new DateOnly(2026, 12, 3));
        var secondShift = secondDay.OpenShift(Staff, 100m);

        await using (var db = NewDb(name))
        {
            db.BusinessDays.AddRange(firstDay, secondDay);
            db.Shifts.AddRange(firstShift, secondShift);
            var product = await StockedProductAsync(db);
            AddSale(db, firstShift, product, "GS-2026-92011", new DateTimeOffset(2026, 12, 2, 21, 0, 0, TimeSpan.FromHours(2)));
            AddSale(db, secondShift, product, "GS-2026-92012", new DateTimeOffset(2026, 12, 3, 21, 0, 0, TimeSpan.FromHours(2)));
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(name);
        var rows = await new ReportQueries(read).GetDailySeriesAsync(WindowFrom, WindowTo, TimeSpan.FromHours(2), default, Cairo);

        Assert.Equal(2, rows.Count);
        Assert.Equal(new DateOnly(2026, 12, 2), rows[0].Date);
        Assert.Equal(new DateOnly(2026, 12, 3), rows[1].Date);
        Assert.All(rows, r => Assert.Equal(25m, r.Revenue));
    }

    [Fact]
    public async Task A_sale_whose_shift_has_no_business_day_falls_back_to_the_shop_calendar_day()
    {
        var name = Guid.NewGuid().ToString("N");
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        var shift = day.OpenShift(Staff, 100m);

        await using (var db = NewDb(name))
        {
            // The shift is stored without its business day, so there is no business date to read for it.
            db.Shifts.Add(shift);
            var product = await StockedProductAsync(db);
            AddSale(db, shift, product, "GS-2026-92021", new DateTimeOffset(2026, 12, 3, 21, 0, 0, TimeSpan.FromHours(2)));
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(name);
        var rows = await new ReportQueries(read).GetDailySeriesAsync(WindowFrom, WindowTo, TimeSpan.FromHours(2), default, Cairo);

        var row = Assert.Single(rows);
        Assert.Equal(new DateOnly(2026, 12, 3), row.Date);
        Assert.Equal(1, row.Invoices);
    }

    private static GHOSTDbContext NewDb(string name)
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);

    private static async Task<Product> StockedProductAsync(GHOSTDbContext db)
    {
        var product = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 25m, Staff);
        product.ApplyMovement(StockMovementType.Purchase, 10m, Staff, "رصيد اختبار", unitCost: 10m);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product;
    }

    private static void AddSale(GHOSTDbContext db, Shift shift, Product product, string invoiceNumber, DateTimeOffset paidAt)
    {
        var sale = Sale.CheckoutCash(
            shift, Staff, invoiceNumber,
            new[] { new Sale.ProductLine(product, 1m, 10m) },
            null, null, $"k-{invoiceNumber}");
        typeof(Sale).GetProperty(nameof(Sale.PaidAt))!.SetValue(sale, paidAt);
        db.Sales.Add(sale);
    }
}

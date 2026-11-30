using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>The large-discount alert: at or above the threshold percent, severity by multiple of the threshold.</summary>
public sealed class DiscountAlertTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);
    private static readonly Guid Admin = Guid.NewGuid();

    private static Sale SaleWithDiscount(Shift shift, Guid staff, decimal discount)
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, Admin);
        p.ApplyMovement(StockMovementType.Purchase, 5m, Admin, "رصيد", unitCost: 1m);
        return Sale.CheckoutCash(shift, staff, "GS-" + Guid.NewGuid().ToString("N")[..5], new[] { new Sale.ProductLine(p, 1m) }, null,
            new Sale.DiscountInput(DiscountType.Fixed, discount, "عميل دائم", Admin), "k" + Guid.NewGuid());
    }

    [Fact]
    public async Task OnlyDiscountsAtOrAboveTheThreshold_AreAlerted_WithTheRightSeverity()
    {
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 100m);
        var small = SaleWithDiscount(shift, staff, 10m);     // 10%: no alert
        var edge = SaleWithDiscount(shift, staff, 20m);      // exactly 20%: alert, Warning
        var huge = SaleWithDiscount(shift, staff, 60m);      // 60% = 3x the threshold: Critical

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(shift);
        db.Sales.AddRange(small, edge, huge);
        await db.SaveChangesAsync();

        var alerts = (await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.LargeDiscount).ToList();

        Assert.Equal(2, alerts.Count);
        Assert.DoesNotContain(alerts, a => a.EntityId == small.Id);
        Assert.Equal("Warning", alerts.Single(a => a.EntityId == edge.Id).Severity);
        Assert.Equal("Critical", alerts.Single(a => a.EntityId == huge.Id).Severity);
    }
}

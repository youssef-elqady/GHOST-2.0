using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Debts;

/// <summary>Debts made by staff are visible to the Admin: one large debt, or more than three in a shift. Thresholds are defaults.</summary>
public sealed class DebtAlertTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);
    private static readonly Guid Admin = Guid.NewGuid();

    private static Sale Debt(Shift shift, Guid staff, decimal price, decimal received)
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", price, Admin);
        p.ApplyMovement(StockMovementType.Purchase, 5m, Admin, "رصيد", unitCost: 1m);
        return Sale.CheckoutCash(shift, staff, "GS-" + Guid.NewGuid().ToString("N")[..5], new[] { new Sale.ProductLine(p, 1m) }, null, null, "k" + Guid.NewGuid(), received, "عميل", allowDebt: true);
    }

    [Fact]
    public async Task LargeDebt_And_ManyDebts_AreAlerted_SmallFewAreNot()
    {
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 100m);
        var sales = new List<Sale> { Debt(shift, staff, 300m, 0m) };            // 300 debt: large
        for (var i = 0; i < 3; i++) sales.Add(Debt(shift, staff, 50m, 0m));      // 4 debts in the shift: many
        var calm = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Guid.NewGuid(), 100m);
        sales.Add(Debt(calm, calm.StaffUserId, 100m, 50m));                      // one small debt: nothing

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.AddRange(shift, calm);
        db.Sales.AddRange(sales);
        await db.SaveChangesAsync();

        var alerts = await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds);

        Assert.Single(alerts, a => a.Type == AlertTypes.LargeDebt);
        Assert.Equal(staff, alerts.Single(a => a.Type == AlertTypes.LargeDebt).StaffUserId);
        Assert.Single(alerts, a => a.Type == AlertTypes.ManyDebtsInShift);
    }
}

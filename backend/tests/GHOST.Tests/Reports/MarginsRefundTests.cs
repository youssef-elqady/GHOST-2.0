using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// A refunded invoice stays on the margins page: leaving it out hid the cost of goods that never came back. When the
/// goods do come back to stock the cost leaves with them (RefundCostTests), so this file pins the other direction - a
/// refund that does not return the goods keeps the cost.
///
/// Hand numbers: one cola sold at 100 with a cost of 40, refunded without return to stock. Kept revenue 0, cost 40, so
/// the product line reads -40, the same figure the profit statement reports.
/// </summary>
public sealed class MarginsRefundTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static (GHOSTDbContext db, Shift shift, Product cola) World()
    {
        var db = NewDb();
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 1000m);
        db.Shifts.Add(shift);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "بداية", unitCost: 40m);
        db.Products.Add(cola);
        db.SaveChanges();
        return (db, shift, cola);
    }

    [Fact]
    public async Task A_refunded_invoice_keeps_its_cost_when_the_goods_do_not_come_back()
    {
        var (db, shift, cola) = World();
        await using var _ = db;

        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-1",
            new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k-margin-1");
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        sale.RefundAll(Admin, "خطأ في الفاتورة", returnToStock: false, shift,
            new Dictionary<Guid, Product> { [cola.Id] = cola }, new HashSet<Guid>());
        await db.SaveChangesAsync();

        var rows = await new ReportQueries(db).GetMarginsAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var row = Assert.Single(rows);

        Assert.Equal(1m, row.Units);
        Assert.Equal(0m, row.Revenue);
        Assert.Equal(40m, row.Cost);
        Assert.Equal(-40m, row.Profit);
    }

    [Fact]
    public async Task A_paid_invoice_still_reads_its_own_revenue_and_cost()
    {
        var (db, shift, cola) = World();
        await using var _ = db;

        db.Sales.Add(Sale.CheckoutCash(shift, Staff, "GS-2026-2",
            new[] { new Sale.ProductLine(cola, 2m) }, null, null, "k-margin-2"));
        await db.SaveChangesAsync();

        var rows = await new ReportQueries(db).GetMarginsAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var row = Assert.Single(rows);

        Assert.Equal(2m, row.Units);
        Assert.Equal(200m, row.Revenue);
        Assert.Equal(80m, row.Cost);
        Assert.Equal(120m, row.Profit);
    }
}

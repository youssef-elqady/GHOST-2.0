using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// A refunded invoice is revenue the shop gave back but cost it already spent: the profit statement subtracts the
/// refund and keeps the cost of the goods. The margins page left refunded invoices out entirely, so the cost of those
/// units appeared on no product line at all and the page could not be reconciled with the dashboard's product cost.
///
/// Hand numbers: one cola sold at 100 with a cost of 40, then refunded. Kept revenue 0, cost 40, so the product line
/// reads -40, the same figure the profit statement reports.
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
    public async Task A_refunded_invoice_keeps_its_cost_on_the_product_line()
    {
        var (db, shift, cola) = World();
        await using var _ = db;

        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-1",
            new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k-margin-1");
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        sale.RefundAll(Admin, "خطأ في الفاتورة", returnToStock: true, shift,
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

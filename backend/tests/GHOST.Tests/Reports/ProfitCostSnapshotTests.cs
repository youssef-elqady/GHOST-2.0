using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// Audit finding GHOST-A3-01, pinned as a regression test: the profit and margin reports must cost the products
/// sold at the FROZEN cost snapshot on each sale line (actual cost of goods sold), never at the product's moving
/// average cost. The scenario is built so the two methods give different answers, so the test can only pass if the
/// report uses the snapshot.
///
/// Hand numbers:
///   10 @ 12 then 10 @ 18  -> moving average 15, stock 20
///   sell 5 at 20          -> revenue 100, cost at the moment of the sale 5 x 15 = 75, stock 15
///   reverse the 10 @ 18   -> stock 5, moving average drops to (15 x 15 - 10 x 18) / 5 = 9
///   the report must still say cost 75 (snapshot), not 45 (5 x 9) and not 5 x the current average.
/// </summary>
public sealed class ProfitCostSnapshotTests
{
    private static GHOSTDbContext NewDb(string name)
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);

    [Fact]
    public async Task Profit_report_costs_sold_products_at_the_sale_line_snapshot_even_after_the_average_cost_moves()
    {
        var name = Guid.NewGuid().ToString("N");
        var staff = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(staff, 100m);
        Product cola;

        await using (var db = NewDb(name))
        {
            db.Shifts.Add(shift);

            cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, admin);
            cola.ApplyMovement(StockMovementType.Purchase, 10m, admin, "first delivery", unitCost: 12m);
            cola.ApplyMovement(StockMovementType.Purchase, 10m, admin, "second delivery", unitCost: 18m);
            Assert.Equal(15m, cola.AvgCost);
            db.Products.Add(cola);
            await db.SaveChangesAsync();

            db.Sales.Add(Sale.CheckoutCash(shift, staff, "GS-2026-93001",
                new[] { new Sale.ProductLine(cola, 5m) }, null, null, "k-snapshot-1"));
            await db.SaveChangesAsync();

            // The purchase is reversed AFTER the sale: the moving average drops to 9, the sold lines keep 15.
            cola.ApplyMovement(StockMovementType.PurchaseReversal, 10m, admin, "returned to supplier", unitCost: 18m);
            Assert.Equal(9m, cola.AvgCost);
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(name);
        var queries = new ReportQueries(read);
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var to = DateTimeOffset.UtcNow.AddDays(1);

        var profit = await queries.GetProfitAsync(from, to);
        Assert.Equal(100m, profit.Statement.ProductRevenue);
        Assert.Equal(75m, profit.Statement.ProductCost);      // 5 x 15 frozen, NOT 5 x 9
        Assert.Equal(25m, profit.Statement.GrossProfit);

        var margins = await queries.GetMarginsAsync(from, to);
        var row = Assert.Single(margins);
        Assert.Equal(5m, row.Units);
        Assert.Equal(100m, row.Revenue);
        Assert.Equal(75m, row.Cost);
        Assert.Equal(25m, row.Profit);
    }
}

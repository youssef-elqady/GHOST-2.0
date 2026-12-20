using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// Owner, 6 Dec 2026: "تكلفتها ترجع طبعا". A refund that puts the goods back on the shelf gives the shop their cost
/// back, so an undone sale costs nothing: 100 sold at a cost of 40 and refunded reads revenue 0, cost 0, profit 0. A
/// refund that does not return the goods - a drink already made and consumed - keeps the cost, and the sale reads -40.
/// The same rule on the per-product margins page, so the two reports cannot disagree about the same refund.
/// </summary>
public sealed class RefundCostTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddHours(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddHours(1);

    private static (GHOSTDbContext db, Shift shift, Product cola) World()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var shift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Staff, 1000m);
        db.Shifts.Add(shift);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "بداية", unitCost: 40m);
        db.Products.Add(cola);
        db.SaveChanges();
        return (db, shift, cola);
    }

    private static async Task<(GHOSTDbContext db, Sale sale, Product cola)> SoldAndRefundedAsync(
        bool returnToStock, bool madeDrink = false)
    {
        var (db, shift, cola) = World();
        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-9",
            new[] { new Sale.ProductLine(cola, 1m) }, null, null, $"k-refund-cost-{Guid.NewGuid():N}");
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        sale.RefundAll(Admin, "خطأ في الفاتورة", returnToStock, shift,
            new Dictionary<Guid, Product> { [cola.Id] = cola },
            madeDrink ? new HashSet<Guid> { cola.Id } : new HashSet<Guid>());
        await db.SaveChangesAsync();
        return (db, sale, cola);
    }

    [Fact]
    public async Task A_refund_that_returns_the_goods_leaves_the_undone_sale_costing_nothing()
    {
        var (db, _, _) = await SoldAndRefundedAsync(returnToStock: true);
        await using var __ = db;
        var queries = new ReportQueries(db);

        var dashboard = await queries.GetDashboardAsync(From, To);
        Assert.Equal(100m, dashboard.GrossRevenue);
        Assert.Equal(100m, dashboard.Refunds);
        Assert.Equal(0m, dashboard.NetRevenue);
        Assert.Equal(40m, dashboard.ProductCost);
        Assert.Equal(40m, dashboard.ReturnedToStockCost);

        var statement = (await queries.GetProfitAsync(From, To)).Statement;
        Assert.Equal(0m, statement.NetRevenue);
        Assert.Equal(40m, statement.ProductCost);
        Assert.Equal(40m, statement.ReturnedToStockCost);
        Assert.Equal(0m, statement.GrossProfit);
        Assert.Equal(0m, statement.NetProfit);

        var margin = Assert.Single(await queries.GetMarginsAsync(From, To));
        Assert.Equal(0m, margin.Revenue);
        Assert.Equal(0m, margin.Cost);
        Assert.Equal(0m, margin.Profit);
    }

    [Fact]
    public async Task A_refund_that_does_not_return_the_goods_keeps_its_cost()
    {
        var (db, _, _) = await SoldAndRefundedAsync(returnToStock: false);
        await using var __ = db;
        var queries = new ReportQueries(db);

        var dashboard = await queries.GetDashboardAsync(From, To);
        Assert.Equal(0m, dashboard.ReturnedToStockCost);

        var statement = (await queries.GetProfitAsync(From, To)).Statement;
        Assert.Equal(0m, statement.NetRevenue);
        Assert.Equal(40m, statement.ProductCost);
        Assert.Equal(0m, statement.ReturnedToStockCost);
        Assert.Equal(-40m, statement.GrossProfit);
        Assert.Equal(-40m, statement.NetProfit);

        var margin = Assert.Single(await queries.GetMarginsAsync(From, To));
        Assert.Equal(40m, margin.Cost);
        Assert.Equal(-40m, margin.Profit);
    }

    [Fact]
    public async Task A_made_drink_never_comes_back_to_stock_so_its_cost_stays()
    {
        // The cashier ticked "return to stock", but this drink was made: nothing went back on the shelf, so the cost stays.
        var (db, _, cola) = await SoldAndRefundedAsync(returnToStock: true, madeDrink: true);
        await using var __ = db;
        var queries = new ReportQueries(db);

        var statement = (await queries.GetProfitAsync(From, To)).Statement;
        Assert.Equal(0m, statement.ReturnedToStockCost);
        Assert.Equal(-40m, statement.GrossProfit);

        var margin = Assert.Single(await queries.GetMarginsAsync(From, To));
        Assert.Equal(40m, margin.Cost);
        _ = cola;
    }

    [Fact]
    public async Task A_partly_paid_invoice_takes_back_its_whole_value_when_it_is_refunded()
    {
        // DEF-2 (register, 19 Dec 2026): invoice 100, cost 40, paid 30, debt 70, refunded with the goods back.
        // The customer gets 30 in cash and the 70 debt is cancelled, so the refund has to take 100 out of revenue.
        // Until it does, the 70 stays a sale and a profit for good: refunds 30, net 70, profit 70.
        var (db, shift, cola) = World();
        await using var __ = db;

        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-9", new[] { new Sale.ProductLine(cola, 1m) }, null, null,
            $"k-refund-partial-{Guid.NewGuid():N}", amountReceived: 30m, debtCustomerName: "عميل", allowDebt: true);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        Assert.Equal(100m, sale.Total);
        Assert.Equal(30m, sale.PaidTotal);
        Assert.Equal(70m, sale.DebtAmount);

        sale.RefundAll(Admin, "العميل غيّر رأيه", true, shift, new Dictionary<Guid, Product> { [cola.Id] = cola });
        await db.SaveChangesAsync();

        var queries = new ReportQueries(db);
        var dashboard = await queries.GetDashboardAsync(From, To);
        Assert.Equal(100m, dashboard.GrossRevenue);
        Assert.Equal(100m, dashboard.Refunds);
        Assert.Equal(0m, dashboard.NetRevenue);
        Assert.Equal(0m, dashboard.OutstandingDebt);

        var statement = (await queries.GetProfitAsync(From, To)).Statement;
        Assert.Equal(0m, statement.NetRevenue);
        Assert.Equal(40m, statement.ProductCost);
        Assert.Equal(40m, statement.ReturnedToStockCost);
        Assert.Equal(0m, statement.NetProfit);

        // The drawer only ever saw the 30 the customer paid, and the goods came back.
        Assert.Equal(1000m, shift.ExpectedCash);
        Assert.Equal(10m, cola.StockQuantity);
    }
}

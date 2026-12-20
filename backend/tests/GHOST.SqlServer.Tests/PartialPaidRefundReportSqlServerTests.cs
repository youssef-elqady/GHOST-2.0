using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// DEF-2 of the register of 19 Dec 2026, on a real SQL Server (CI scratch database only): an invoice of 100 with 30 paid
/// and 70 owed, refunded with the goods back. The customer gets 30 in cash and the 70 debt is cancelled, so the refund has
/// to take 100 out of revenue. On the unfixed code the refund carries only the 30 that was paid, and the other 70 stays
/// revenue and profit for good: refunds 30, net 70, profit 70. Every figure is a change from a baseline taken first,
/// because the scratch database is shared with other scenarios.
/// </summary>
public sealed class PartialPaidRefundReportSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddDays(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddDays(2);

    private sealed record Figures(
        decimal Gross,
        decimal Refunds,
        decimal Net,
        decimal Debt,
        decimal ProductCost,
        decimal ReturnedCost,
        decimal NetProfit,
        decimal Drawer,
        decimal Stock);

    private static async Task<Guid> SeedProductAsync(Guid createdBy)
    {
        await using var db = ScratchDb.NewContext();
        var product = Product.CreateActive("DEF2_" + Guid.NewGuid().ToString("N")[..8], null, null, "DEF2", "pcs", 100m, createdBy);
        product.ApplyMovement(StockMovementType.Purchase, 10m, createdBy, "scratch seed", unitCost: 80m);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    private static async Task SellAndRefundAsync(Guid admin, Guid staff, Guid shiftId, Guid productId)
    {
        await using var db = ScratchDb.NewContext();
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        var product = await db.Products.SingleAsync(p => p.Id == productId);
        var sale = Sale.CheckoutCash(shift!, staff, "GS-DEF2-" + Guid.NewGuid().ToString("N")[..6],
            new[] { new Sale.ProductLine(product, 1m) }, null, null,
            "ci-def2-" + Guid.NewGuid(), amountReceived: 30m, debtCustomerName: "DEF2 customer", allowDebt: true);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        Assert.Equal(100m, sale.Total);
        Assert.Equal(30m, sale.PaidTotal);
        Assert.Equal(70m, sale.DebtAmount);

        sale.RefundAll(admin, "DEF-2", returnToStock: true, shift, new Dictionary<Guid, Product> { [product.Id] = product });
        await db.SaveChangesAsync();
    }

    private static async Task<(decimal Revenue, decimal Refunds, decimal Net)> DailyTotalsAsync()
    {
        await using var db = ScratchDb.NewContext();
        var rows = await new ReportQueries(db).GetDailySeriesAsync(From, To, TimeSpan.FromHours(2), default);
        return (rows.Sum(r => r.Revenue), rows.Sum(r => r.Refunds), rows.Sum(r => r.NetRevenue));
    }

    private static async Task<Figures> ReadAsync(Guid shiftId, Guid productId)
    {
        await using var db = ScratchDb.NewContext();
        var queries = new ReportQueries(db);
        var dashboard = await queries.GetDashboardAsync(From, To);
        var statement = (await queries.GetProfitAsync(From, To)).Statement;
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        var stock = await db.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync();
        return new Figures(
            dashboard.GrossRevenue,
            dashboard.Refunds,
            dashboard.NetRevenue,
            dashboard.OutstandingDebt,
            dashboard.ProductCost,
            dashboard.ReturnedToStockCost,
            statement.NetProfit,
            shift!.ExpectedCash,
            stock);
    }

    [ScratchFact]
    public async Task A_partly_paid_invoice_refunded_takes_its_whole_value_back_out_of_revenue()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await SeedProductAsync(admin);

        var before = await ReadAsync(shiftId, productId);
        Assert.Equal(10m, before.Stock);

        await SellAndRefundAsync(admin, staff, shiftId, productId);

        var after = await ReadAsync(shiftId, productId);

        // Everything the sale and its refund moved, in one comparison, so a failing run prints every figure at once:
        //   revenue +100   refunds +100   net 0   profit 0   debt 0
        //   product cost +80, and +80 of it back on the shelf, so the undone sale costs nothing
        //   drawer 0 (the customer's 30 went in and came straight back out), stock back where it started
        // On the unfixed code this reads: refunds +30, net +70, profit +70, debt 0 - the 70 stays a sale for good.
        var delta = new Figures(
            after.Gross - before.Gross,
            after.Refunds - before.Refunds,
            after.Net - before.Net,
            after.Debt - before.Debt,
            after.ProductCost - before.ProductCost,
            after.ReturnedCost - before.ReturnedCost,
            after.NetProfit - before.NetProfit,
            after.Drawer - before.Drawer,
            after.Stock - before.Stock);

        Assert.Equal(new Figures(100m, 100m, 0m, 0m, 80m, 80m, 0m, 0m, 0m), delta);
    }

    [ScratchFact]
    public async Task The_daily_row_and_the_employee_report_carry_the_refund_on_a_real_database()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await SeedProductAsync(admin);

        var dailyBefore = await DailyTotalsAsync();
        await SellAndRefundAsync(admin, staff, shiftId, productId);
        var dailyAfter = await DailyTotalsAsync();

        // The day keeps nothing: +100 sold, +100 given back, net unchanged.
        Assert.Equal(dailyBefore.Revenue + 100m, dailyAfter.Revenue);
        Assert.Equal(dailyBefore.Refunds + 100m, dailyAfter.Refunds);
        Assert.Equal(dailyBefore.Net, dailyAfter.Net);

        await using var db = ScratchDb.NewContext();
        var employee = Assert.Single(await new ReportQueries(db).GetEmployeeReportAsync(From, To),
            r => r.StaffUserId == staff);
        Assert.Equal(100m, employee.Revenue);
        Assert.Equal(100m, employee.Refunds);
        Assert.Equal(0m, employee.NetRevenue);
    }
}

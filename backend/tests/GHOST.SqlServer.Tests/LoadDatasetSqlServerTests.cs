using System.Diagnostics;
using GHOST.Application.Reports;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Audit §13: a realistic dataset on a real SQL Server, and the read paths measured against it.
/// Appends its own uniquely named rows only (the scratch database is shared); every assertion is a lower bound or a
/// time bound, never an absolute count.
///
/// Target shape from the audit brief: 10 employees, 30 products, 100 invoices, 200 lines, 50 stock movements,
/// 20 refunds. Sessions and 30 days of spread need their own business days, which this shared scratch database
/// cannot host (one open day at a time), so this test covers the money volume that drives the reports and says so.
/// </summary>
public sealed class LoadDatasetSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private const int InvoiceTarget = 100;
    private const int ProductTarget = 30;
    private const int RefundTarget = 20;
    private const int MovementTarget = 50;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(2);

    [ScratchFact]
    public async Task Hundred_invoices_and_their_refunds_keep_reports_and_paging_under_two_seconds()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1_000m);

        // 10 employees on top of the shift owner (the audit brief's head count).
        for (var i = 0; i < 10; i++)
            await ScratchDb.SeedStaffRoleUserAsync("load");

        // 30 products, each with 200 units on the shelf.
        var products = new List<Guid>();
        for (var i = 0; i < ProductTarget; i++)
            products.Add(await ScratchDb.SeedProductAsync(admin, 20m + i, 200m));

        // Two untimed checkouts first: the container's first requests pay connection, JIT and plan warmup,
        // which is not what the latency budget is about.
        for (var warmup = 0; warmup < 2; warmup++)
        {
            var warm = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(products[warmup], 1) }, null, null, "load-warm-" + Guid.NewGuid().ToString("N")));
            Assert.True(warm.IsSuccess, warm.Error);
        }

        // 100 invoices, 2 lines each = 200 sale lines.
        var saleIds = new List<Guid>();
        var checkoutTimes = new List<TimeSpan>();
        for (var i = 0; i < InvoiceTarget; i++)
        {
            var lines = new[]
            {
                new SaleLineInput(products[i % ProductTarget], 1),
                new SaleLineInput(products[(i + 7) % ProductTarget], 2),
            };
            var stopwatch = Stopwatch.StartNew();
            var result = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
                shiftId, staff, false, lines, null, null, "load-" + Guid.NewGuid().ToString("N")));
            stopwatch.Stop();
            Assert.True(result.IsSuccess, result.Error);
            saleIds.Add(result.Value!.Id);
            checkoutTimes.Add(stopwatch.Elapsed);
        }

        // 50 more stock movements (purchases), the audit brief's movement count.
        for (var i = 0; i < MovementTarget; i++)
        {
            await using var db = ScratchDb.NewContext();
            var product = await db.Products.FirstAsync(p => p.Id == products[i % ProductTarget]);
            product.ApplyMovement(StockMovementType.Purchase, 5m, admin, "load seed", unitCost: 10m);
            await db.SaveChangesAsync();
        }

        // 20 refunds of paid invoices from the same open shift.
        var refunded = 0;
        foreach (var saleId in saleIds.Take(RefundTarget))
        {
            var (handler, db) = ScratchDb.NewSaleHandler();
            await using var _ = db;
            var result = await handler.RefundAsync(saleId, admin, "load refund", returnToStock: true, shiftId, actorIsAdmin: true);
            Assert.True(result.IsSuccess, result.Error);
            refunded++;
        }
        Assert.Equal(RefundTarget, refunded);

        var from = DateTimeOffset.UtcNow.AddDays(-2);
        var to = DateTimeOffset.UtcNow.AddDays(2);

        await using var read = ScratchDb.NewContext();
        var reports = new ReportQueries(read);

        var dashboard = await TimedAsync("dashboard", () => reports.GetDashboardAsync(from, to));
        var profit = await TimedAsync("profit", () => reports.GetProfitAsync(from, to));
        var margins = await TimedAsync("margins", () => reports.GetMarginsAsync(from, to));
        var daily = await TimedAsync("daily series", () => reports.GetDailySeriesAsync(from, to, TimeSpan.FromHours(2)));

        var salesRepository = new SaleRepository(read);
        var firstPage = await TimedAsync("sales list", () => salesRepository.ListAsync(null, null, null));
        var byShift = await TimedAsync("sales by shift", () => salesRepository.ListAsync(shiftId, null, null));

        // What the dataset actually contains, as lower bounds (the scratch database is shared).
        Assert.True(firstPage.Count >= InvoiceTarget, $"expected at least {InvoiceTarget} invoices, saw {firstPage.Count}");
        Assert.True(byShift.Count >= InvoiceTarget);
        Assert.True(margins.Count > 0);

        // Checkout latency on a database that already holds the history.
        checkoutTimes.Sort();
        var p50 = checkoutTimes[checkoutTimes.Count / 2];
        var p95 = checkoutTimes[(int)(checkoutTimes.Count * 0.95) - 1];
        Console.WriteLine($"checkout p50={p50.TotalMilliseconds:0} ms, p95={p95.TotalMilliseconds:0} ms over {checkoutTimes.Count} invoices");
        Console.WriteLine($"refunds={refunded}, products={ProductTarget}, movements={MovementTarget}, employees=11");

        Assert.True(p95 < TimeSpan.FromMilliseconds(1500), $"checkout p95 {p95.TotalMilliseconds:0} ms is above 1500 ms");
        _ = dashboard;
        _ = profit;
        _ = daily;
    }

    private static async Task<T> TimedAsync<T>(string label, Func<Task<T>> run)
    {
        var stopwatch = Stopwatch.StartNew();
        var value = await run();
        stopwatch.Stop();
        Console.WriteLine($"{label}: {stopwatch.ElapsedMilliseconds} ms");
        Assert.True(stopwatch.Elapsed < Budget, $"{label} took {stopwatch.ElapsedMilliseconds} ms (budget {Budget.TotalMilliseconds:0} ms)");
        return value;
    }
}

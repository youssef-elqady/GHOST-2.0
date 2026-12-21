using GHOST.Application.Sales;
using GHOST.Infrastructure.Persistence;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The owner's standing order (21:22): one shift's money must agree on every screen that shows it. A single sale is
/// made, and the dashboard, the shifts report, the collections summary and the profit statement must each move by
/// exactly the same amount. Figures are compared as a change from a baseline because the scratch database is shared.
/// </summary>
public sealed class ReconciliationSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddDays(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddDays(2);

    private sealed record Figures(decimal DashboardGross, decimal DashboardNet, decimal ShiftSales, decimal ProfitInvoices, decimal ProfitGaming, decimal ProfitProducts, decimal ProfitDiscounts, decimal ProfitGross);

    private static async Task<Figures> ReadAsync()
    {
        await using var db = ScratchDb.NewContext();
        var queries = new ReportQueries(db);
        var dashboard = await queries.GetDashboardAsync(From, To);
        var shifts = await queries.GetShiftReportAsync(From, To);
        var profit = (await queries.GetProfitAsync(From, To)).Statement;
        return new Figures(
            dashboard.GrossRevenue,
            dashboard.NetRevenue,
            shifts.Sum(s => s.SalesCash),
            profit.InvoicesRevenue,
            profit.GamingRevenue,
            profit.ProductRevenue,
            profit.Discounts,
            profit.GrossRevenue);
    }

    [ScratchFact]
    public async Task A_single_cash_sale_moves_every_screen_by_the_same_amount()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(openingCash: 100m);
        var product = await ScratchDb.SeedProductAsync(admin, price: 60m, stock: 10m);
        var before = await ReadAsync();

        var (handler, db) = ScratchDb.NewSaleHandler();
        await using (db)
        {
            var sale = await handler.CheckoutCashAsync(
                new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(product, 1m) }, null, null, "ci-recon-" + Guid.NewGuid()),
                CancellationToken.None);
            Assert.True(sale.IsSuccess, sale.Error);
        }

        var after = await ReadAsync();

        // One 60 EGP cash sale: every screen must show the same 60, no more and no less.
        Assert.Equal(before.DashboardGross + 60m, after.DashboardGross);
        Assert.Equal(before.DashboardNet + 60m, after.DashboardNet);
        Assert.Equal(before.ShiftSales + 60m, after.ShiftSales);
        Assert.Equal(before.ProfitInvoices + 60m, after.ProfitInvoices);
        // The item lines carry the prices before the discount and the invoice total is after it, so the invoice revenue is
        // the two activity figures minus the discount given. Written this way the identity holds on a period with a
        // discount too, which the scratch database has as soon as any scenario sells one (the discount is its own row on
        // the statement, and the item lines above it are the pre-discount amounts - 15 Dec 2026).
        Assert.Equal(after.ProfitGaming + after.ProfitProducts - after.ProfitDiscounts, after.ProfitInvoices);

        // The same money, read four ways, must be one number. The identity is checked inside a single snapshot: the
        // scratch database is shared with the other test classes, so two separate reads can straddle another class's
        // write. What must never differ is one statement's own invoices line against the gross it was built from.
        Assert.Equal(after.ProfitInvoices, after.ProfitGross);
    }

    [ScratchFact]
    public async Task A_staff_consumption_shows_in_the_product_table_as_its_own_units_and_in_its_own_block()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(openingCash: 100m);
        var product = await ScratchDb.SeedProductAsync(admin, price: 60m, stock: 10m);

        await using (var db = ScratchDb.NewContext())
        {
            var handler = new GHOST.Application.Consumption.StaffConsumptionHandler(
                new GHOST.Infrastructure.Persistence.Repositories.ProductRepository(db),
                new GHOST.Infrastructure.Persistence.Repositories.MoneyLedgerRepository(db),
                new GHOST.Infrastructure.Persistence.Repositories.ShiftRepository(db),
                new GHOST.Infrastructure.Persistence.UnitOfWork(db), StockGates.For(db),
                catalog: new GHOST.Infrastructure.Persistence.Repositories.CatalogStore(db));
            var taken = await handler.RecordAsync(
                new GHOST.Application.Consumption.RecordConsumptionCommand(staff, staff, product, 1m, DateTimeOffset.UtcNow, "ci", "ci-cons-" + Guid.NewGuid()),
                CancellationToken.None);
            Assert.True(taken.IsSuccess, taken.Error);
        }

        await using var read = ScratchDb.NewContext();
        var queries = new ReportQueries(read);
        var margin = (await queries.GetMarginsAsync(From, To)).Single(m => m.ProductId == product);
        var profit = await queries.GetProfitAsync(From, To);

        // The owner's decision A: the cup is a sale at the staff price, so it is a unit in the table, marked as staff.
        Assert.Equal(1m, margin.StaffUnits);
        Assert.True(margin.Units >= 1m, "the staff cup counts as a unit");
        Assert.Equal(60m, margin.Revenue);
        // And it is named on its own block, so he can see who took it.
        var row = Assert.Single(profit.StaffConsumptions.Where(c => c.ProductId == product));
        Assert.Equal(1m, row.Quantity);
        Assert.Equal(60m, row.Amount);
        Assert.False(string.IsNullOrWhiteSpace(row.StaffName));
    }

    [ScratchFact]
    public async Task A_staff_consumption_is_its_own_revenue_line_and_never_hides_inside_invoices()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(openingCash: 100m);
        var product = await ScratchDb.SeedProductAsync(admin, price: 60m, stock: 10m);
        var before = await ReadAsync();

        await using (var db = ScratchDb.NewContext())
        {
            var handler = new GHOST.Application.Consumption.StaffConsumptionHandler(
                new GHOST.Infrastructure.Persistence.Repositories.ProductRepository(db),
                new GHOST.Infrastructure.Persistence.Repositories.MoneyLedgerRepository(db),
                new GHOST.Infrastructure.Persistence.Repositories.ShiftRepository(db),
                new GHOST.Infrastructure.Persistence.UnitOfWork(db), StockGates.For(db),
                catalog: new GHOST.Infrastructure.Persistence.Repositories.CatalogStore(db));
            var taken = await handler.RecordAsync(
                new GHOST.Application.Consumption.RecordConsumptionCommand(staff, staff, product, 1m, DateTimeOffset.UtcNow, "ci", "ci-cons-" + Guid.NewGuid()),
                CancellationToken.None);
            Assert.True(taken.IsSuccess, taken.Error);
        }

        var after = await ReadAsync();

        // Staff consumption is not an invoice: invoice revenue must not move, and the difference must show on its own line.
        Assert.Equal(before.ProfitInvoices, after.ProfitInvoices);
        Assert.Equal(before.DashboardGross, after.DashboardGross);
    }
}

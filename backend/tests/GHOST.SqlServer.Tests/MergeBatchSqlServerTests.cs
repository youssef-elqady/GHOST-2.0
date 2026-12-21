using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Alerts;
using GHOST.Application.Sales;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GHOST.SqlServer.Tests;

/// <summary>Real SQL Server (CI scratch database only): the production runner path, the short-payment rule, and the cashier-refund alert query.</summary>
public sealed class MergeBatchSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static ServiceProvider BuildProduction()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<GHOSTDbContext>(o => o.UseSqlServer(ScratchDb.ConnectionString));
        services.AddScoped<IWriteTransaction, SqlWriteTransaction>();
        services.AddScoped<SaleHandler>(sp =>
        {
            var db = sp.GetRequiredService<GHOSTDbContext>();
            return new SaleHandler(new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
                new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), writeTransaction: sp.GetRequiredService<IWriteTransaction>());
        });
        services.AddSingleton<IDeadlockRetryRunner, DeadlockRetryRunner>();
        return services.BuildServiceProvider();
    }

    [ScratchFact]
    public async Task Production_runner_completes_a_real_checkout_without_a_dispose_crash_and_saves_one_invoice()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);
        var key = "runner-" + Guid.NewGuid();
        await using var provider = BuildProduction();
        var runner = provider.GetRequiredService<IDeadlockRetryRunner>();
        var cmd = new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(productId, 2) }, null, null, key);

        var result = await runner.RunAsync<SaleHandler, GHOST.Application.Common.Result.Result<SaleDto>>("Sale.Checkout", key, (h, ct) => h.CheckoutCashAsync(cmd, ct));

        Assert.True(result.IsSuccess, result.Error);
        await using var read = ScratchDb.NewContext();
        Assert.Equal(1, await read.Sales.CountAsync(s => s.IdempotencyKey == key));
    }

    [ScratchFact]
    public async Task Short_payment_is_refused_without_the_debt_choice_and_saves_nothing_then_records_the_debt_with_it()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 45m, stock: 10);
        var key = "short-" + Guid.NewGuid();
        CheckoutCommand Cmd(bool debt) => new(shiftId, staff, false, new[] { new SaleLineInput(productId, 2) }, null, null, key, 80m, "عميل اختبار", null, false, debt);

        var refused = await ScratchDb.CheckoutWithRetryAsync(Cmd(false));
        Assert.False(refused.IsSuccess);
        Assert.Contains("Remaining: 10", refused.Error);
        await using (var read = ScratchDb.NewContext())
        {
            Assert.Equal(0, await read.Sales.CountAsync(s => s.IdempotencyKey == key));
            Assert.Equal(10m, (await read.Products.SingleAsync(p => p.Id == productId)).StockQuantity);
        }

        var ok = await ScratchDb.CheckoutWithRetryAsync(Cmd(true));
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(10m, ok.Value!.DebtAmount);
        Assert.Equal(80m, ok.Value.PaidTotal);
    }

    [ScratchFact]
    public async Task Cashier_refund_alert_query_runs_on_sql_server_and_returns_the_alert()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 30m, stock: 10);
        var sale = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(productId, 1) }, null, null, "ref-" + Guid.NewGuid()));
        Assert.True(sale.IsSuccess, sale.Error);

        var (handler, db) = ScratchDb.NewSaleHandler();
        await using (db)
        {
            var refund = await handler.RefundAsync(sale.Value!.Id, staff, "الزبون غيّر رأيه", true, null, CancellationToken.None, actorIsAdmin: false);
            Assert.True(refund.IsSuccess, refund.Error);
        }

        await using var qdb = ScratchDb.NewContext();
        var alerts = await new AlertQueries(qdb).GetAlertsAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), new AlertThresholds(1000m, 1000m, 100m, 100, 100000m));
        Assert.Contains(alerts, a => a.Type == AlertTypes.StaffRefund && a.EntityId == sale.Value.Id);
    }
}

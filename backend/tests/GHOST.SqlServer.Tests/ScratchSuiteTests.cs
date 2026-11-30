using GHOST.Application.Sales;
using GHOST.Application.Sessions;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Real SQL Server tests on a scratch database. Test IDs (SC-xx) map to docs/engineering/GHOST-TEST-STRATEGY.md.
/// Every scenario uses new rows only and never deletes. Concurrency tests use one DbContext per request.
/// </summary>
public sealed class ScratchSuiteTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public ScratchSuiteTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private void Report(string name, System.Collections.Concurrent.ConcurrentBag<DeadlockRetryEvent> retries, params (string Label, object Value)[] counts)
        => _output.WriteLine($"{name}: deadlock retries={retries.Count}; " + string.Join("; ", counts.Select(c => $"{c.Label}={c.Value}")));

    // One scenario at a time: the database allows only one open shift. LeaveAsync closes what the scenario opened.
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    // SC-01 All migrations are applied.
    [ScratchFact]
    public async Task SC01_all_migrations_are_applied()
    {
        await using var db = ScratchDb.NewContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
    }

    // SC-02 Append-only triggers on the cash ledger, stock movements and the audit log reject UPDATE and DELETE (statement triggers fire
    // even when no row matches, so no data is needed; everything runs in a transaction that is rolled back).
    [ScratchFact]
    public async Task SC02_append_only_triggers_reject_update_and_delete()
    {
        foreach (var statement in new[]
        {
            "UPDATE dbo.CashTransactions SET Amount = Amount WHERE 1 = 0",
            "DELETE FROM dbo.CashTransactions WHERE 1 = 0",
            "UPDATE dbo.AuditLogs SET Action = Action WHERE 1 = 0",
            "DELETE FROM dbo.AuditLogs WHERE 1 = 0",
            "UPDATE dbo.StockMovements SET QtyDelta = QtyDelta WHERE 1 = 0",
            "DELETE FROM dbo.StockMovements WHERE 1 = 0",
        })
        {
            await using var connection = new SqlConnection(ScratchDb.ConnectionString);
            await connection.OpenAsync();
            await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = statement;
            var error = await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Contains("append-only", error.Message, StringComparison.OrdinalIgnoreCase);
            try { await tx.RollbackAsync(); } catch (InvalidOperationException) { }
        }
    }

    // SC-03 Two simultaneous checkouts of the LAST unit: exactly one wins, stock is never negative or deducted twice.
    [ScratchFact]
    public async Task SC03_two_concurrent_sales_of_the_last_unit_sell_it_once()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 1);

        async Task<bool> Sell(string key)
        {
            var result = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(productId, 1) }, null, null, key));
            return result.IsSuccess;
        }

        var results = await Task.WhenAll(Sell("sc03-a-" + Guid.NewGuid()), Sell("sc03-b-" + Guid.NewGuid()));

        Assert.Equal(1, results.Count(r => r));
        await using var check = ScratchDb.NewContext();
        Assert.Equal(0m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        Assert.Equal(1, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
    }

    // SC-04 Many simultaneous sales against limited stock: sold units == stock removed, never below zero.
    [ScratchFact]
    public async Task SC04_stress_20_concurrent_sales_of_5_units()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 5);

        var retries = new System.Collections.Concurrent.ConcurrentBag<DeadlockRetryEvent>();
        var tasks = Enumerable.Range(0, 20).Select(async i =>
        {
            var r = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(productId, 1) }, null, null, "sc04-" + i + "-" + Guid.NewGuid()), retries);
            return r.IsSuccess;
        }).ToArray();
        var ok = (await Task.WhenAll(tasks)).Count(x => x);

        await using var check = ScratchDb.NewContext();
        var stock = await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync();
        Assert.InRange(ok, 1, 5);
        Assert.Equal(5 - ok, stock);
        Assert.True(stock >= 0);
        Assert.Equal(ok, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
        // Row counts: one cash movement and one stock movement per invoice that won, nothing extra.
        var cashRows = await check.CashTransactions.CountAsync(c => c.ShiftId == shiftId && c.Type == CashTransactionType.SaleCash);
        var stockRows = await check.StockMovements.CountAsync(m => m.ProductId == productId && m.Type == StockMovementType.Sale);
        Assert.Equal(ok, cashRows);
        Assert.Equal(ok, stockRows);
        Report("SC04", retries, ("requests", 20), ("succeeded", ok), ("sales", ok), ("cashRows", cashRows), ("stockRows", stockRows), ("stockLeft", stock));
    }

    // SC-05 The same checkout sent 8 times at once (double tap / retry after timeout): one invoice, one stock deduction.
    [ScratchFact]
    public async Task SC05_same_key_concurrently_creates_one_invoice()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);
        var key = "sc05-" + Guid.NewGuid();

        var retries = new System.Collections.Concurrent.ConcurrentBag<DeadlockRetryEvent>();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(productId, 2) }, null, null, key), retries)));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error));
        Assert.Single(results.Select(r => r.Value!.Id).Distinct());
        await using var check = ScratchDb.NewContext();
        Assert.Equal(8m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        Assert.Equal(1, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
        var cashRows = await check.CashTransactions.CountAsync(c => c.ShiftId == shiftId && c.Type == CashTransactionType.SaleCash);
        var stockRows = await check.StockMovements.CountAsync(m => m.ProductId == productId && m.Type == StockMovementType.Sale);
        Assert.Equal(1, cashRows);
        Assert.Equal(1, stockRows);
        Assert.Equal(140m, await check.Shifts.Where(s => s.Id == shiftId).Select(s => s.ExpectedCash).SingleAsync()); // 100 opening + one 2 x 20
        Report("SC05", retries, ("requests", 8), ("sales", 1), ("cashRows", cashRows), ("stockRows", stockRows), ("stockLeft", 8));
    }

    // SC-06 Two separate purchases with identical cart content and different keys are both created.
    [ScratchFact]
    public async Task SC06_identical_carts_with_different_keys_are_two_invoices()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);

        for (var i = 0; i < 2; i++)
        {
            var (handler, db) = ScratchDb.NewSaleHandler();
            await using var _ = db;
            var r = await handler.CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(productId, 2) }, null, null, "sc06-" + i + "-" + Guid.NewGuid()));
            Assert.True(r.IsSuccess, r.Error);
        }

        await using var check = ScratchDb.NewContext();
        Assert.Equal(2, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
        Assert.Equal(6m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
    }

    // SC-07 Same key with different content is rejected.
    [ScratchFact]
    public async Task SC07_same_key_different_cart_is_rejected()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);
        var key = "sc07-" + Guid.NewGuid();

        var (h1, d1) = ScratchDb.NewSaleHandler();
        await using (d1)
            Assert.True((await h1.CheckoutCashAsync(new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(productId, 1) }, null, null, key))).IsSuccess);
        var (h2, d2) = ScratchDb.NewSaleHandler();
        await using (d2)
            Assert.False((await h2.CheckoutCashAsync(new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(productId, 3) }, null, null, key))).IsSuccess);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(9m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
    }

    // SC-08 Two concurrent refund requests for the SAME invoice (same Admin, double tap / two tabs): one refund, stock returned once, cash leaves once.
    // The database allows only one open shift, so the Admin is the cashier here. A staff-sale plus Admin-refund variant
    // waits for the product decision on which shift an Admin refund posts to.
    [ScratchFact]
    public async Task SC08_concurrent_duplicate_refund_same_invoice_refunds_once()
    {
        var admin = await ScratchDb.SeedUserAsync("adm");
        var (_, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(shiftOwner: admin);
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);

        var (sh, sdb) = ScratchDb.NewSaleHandler();
        SaleDto sale;
        await using (sdb)
            sale = (await sh.CheckoutCashAsync(new CheckoutCommand(shiftId, admin, false, new[] { new SaleLineInput(productId, 4) }, null, null, "sc08-" + Guid.NewGuid()))).Value!;

        async Task<bool> Refund()
        {
            var (handler, db) = ScratchDb.NewSaleHandler();
            await using var _ = db;
            return (await handler.RefundAsync(sale.Id, admin, "scratch test", true, null)).IsSuccess;
        }

        var results = await Task.WhenAll(Refund(), Refund());

        Assert.Equal(1, results.Count(r => r));
        await using var check = ScratchDb.NewContext();
        Assert.Equal(10m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        // opening 100 + sale 80 - refund 80
        Assert.Equal(100m, await check.Shifts.Where(s => s.Id == shiftId).Select(s => s.ExpectedCash).SingleAsync());
    }

    // SC-09 Power cut: active session is flagged after a long heartbeat gap, outage is not billed, Admin approves once, all audited.
    [ScratchFact]
    public async Task SC09_power_cut_flow_on_real_database()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        Guid sessionId;
        await using (var db = ScratchDb.NewContext())
        {
            var device = new Device("PS5-" + Guid.NewGuid().ToString("N")[..6], "PS5");
            device.SetRate(PlayType.Single, 60m);
            device.MarkAsRunning(PlayType.Single); // a session in progress occupies its device, as StartSession does
            db.Devices.Add(device);
            var session = new Session(shiftId, device.Id, PlayType.Single, 60m);
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            sessionId = session.Id;
        }

        // Fixture: the session really started 4 hours ago (before the simulated outage that began 3 hours ago).
        // Without this the session starts "now" and the later approved end time (now - 1 minute) is before it started.
        var sessionStart = DateTimeOffset.UtcNow.AddHours(-4);
        await using (var backdate = ScratchDb.NewContext())
        {
            await backdate.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SessionSegments SET StartedAt = {sessionStart} WHERE SessionId = {sessionId}");
            await backdate.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Sessions SET CreatedAt = {sessionStart} WHERE Id = {sessionId}");
        }

        PowerOutageHandler Handler(GHOSTDbContext db) => new(
            new OutageRepository(db), new SessionRepository(db), new UnitOfWork(db), new AuditTrail(db), new SystemAuditTrail(db));

        // The system "was running" 3 hours ago and comes back now. The singleton heartbeat row is set directly (scratch DB only).
        var lastBeat = DateTimeOffset.UtcNow.AddHours(-3);
        await using (var seed = ScratchDb.NewContext())
        {
            await new OutageRepository(seed).SaveHeartbeatAsync(lastBeat);
            await seed.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SystemHeartbeats SET BeatAt = {lastBeat} WHERE Id = 1");
        }
        await using (var db = ScratchDb.NewContext())
        {
            var r = await Handler(db).RecoverAsync(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
            Assert.True(r.OutageDetected);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var s = await db.Sessions.Include(x => x.Segments).ThenInclude(x => x.Pauses).SingleAsync(x => x.Id == sessionId);
            // New flow (Youssef, 3:45 AM): the session closes by itself at the last saved moment. Nothing waits for an Admin.
            Assert.False(s.NeedsReview);
            Assert.Equal(SessionStatus.Completed, s.Status);
            Assert.Null(s.ReviewedAt);
            Assert.Equal(lastBeat.ToUnixTimeSeconds(), s.Segments.Single().EndedAt!.Value.ToUnixTimeSeconds());
            Assert.True(await db.AuditLogs.AnyAsync(a => a.EntityId == sessionId.ToString() && a.Action == "Session.PowerOutageDetected"));
        }

        // The admin notice is acknowledged once.
        await using (var db = ScratchDb.NewContext())
        {
            var ok = await Handler(db).AcknowledgeAsync(sessionId, admin, DateTimeOffset.UtcNow);
            Assert.True(ok.IsSuccess, ok.Error);
        }
        await using (var db = ScratchDb.NewContext())
        {
            var again = await Handler(db).AcknowledgeAsync(sessionId, admin, DateTimeOffset.UtcNow);
            Assert.False(again.IsSuccess);
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.EntityId == sessionId.ToString() && a.Action == "Session.OutageAcknowledged"));
        }
    }
    // SC-10 The same stock receipt sent 6 times at once (double tap / retry): one receipt, stock up once, cash out once.
    [ScratchFact]
    public async Task SC10_same_key_stock_receipt_concurrently_is_recorded_once()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 0);
        var key = "sc10-" + Guid.NewGuid();

        var retries = new System.Collections.Concurrent.ConcurrentBag<DeadlockRetryEvent>();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            ScratchDb.ReceiptWithRetryAsync(new GHOST.Application.Inventory.CreateReceiptCommand(
                shiftId, staff, "Supplier", new[] { new GHOST.Application.Inventory.ReceiptLineInput(productId, 10, 5m, null) }, "INV-SC10", null, key), retries)));

        // Winner and losers that lost on the unique index all report the one receipt. A loser that hit a RowVersion
        // conflict instead (stock/drawer changed) may report a retryable error, but must never create a second receipt.
        Assert.Contains(results, r => r.IsSuccess);
        Assert.Single(results.Where(r => r.IsSuccess).Select(r => r.Value!.Id).Distinct());
        await using var check = ScratchDb.NewContext();
        Assert.Equal(1, await check.StockReceipts.CountAsync(r => r.ShiftId == shiftId));
        Assert.Equal(10m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        Assert.Equal(50m, 100m - await check.Shifts.Where(s => s.Id == shiftId).Select(s => s.ExpectedCash).SingleAsync());
        // With the key lock every duplicate gets the ORIGINAL receipt: all six succeed.
        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error));
        Report("SC10", retries, ("requests", 6), ("receipts", 1), ("stockQty", 10));
    }
}

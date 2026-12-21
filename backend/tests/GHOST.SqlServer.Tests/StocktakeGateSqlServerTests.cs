using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Consumption;
using GHOST.Application.Inventory;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The stocktake gate on a real SQL Server (owner, 21 Dec 2026): a movement is refused while a count is open, the refusal
/// leaves no trace of any kind, a start and a movement cannot overlap in either direction, a failed start releases the
/// gate, a movement that fails after the gate writes nothing, the lock timeout says so and writes nothing, and sales keep
/// running side by side because the gate is shared for movements.
/// </summary>
public sealed class StocktakeGateSqlServerTests
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private const int ShortTimeout = 150;

    private static SaleHandler SalesFor(GHOSTDbContext db, int timeoutMilliseconds = StockWriteGate.TimeoutMilliseconds)
        => new(new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
            new UnitOfWork(db), new AuditTrail(db), Gate(db, timeoutMilliseconds),
            writeTransaction: new SqlWriteTransaction(db));

    private static StocktakeHandler CountsFor(GHOSTDbContext db, int timeoutMilliseconds = StockWriteGate.TimeoutMilliseconds)
        => new(new StocktakeRepository(db), new ProductRepository(db), new UnitOfWork(db), new AuditTrail(db),
            Gate(db, timeoutMilliseconds), new SqlWriteTransaction(db));

    private static StockReceiptHandler ReceiptsFor(GHOSTDbContext db)
        => new(new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            new AuditTrail(db), Gate(db), writeTransaction: new SqlWriteTransaction(db));

    private static StaffConsumptionHandler ConsumptionsFor(GHOSTDbContext db)
        => new(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            Gate(db), writeTransaction: new SqlWriteTransaction(db));

    private static InventoryHandler InventoryFor(GHOSTDbContext db)
        => new(new ProductRepository(db), new UnitOfWork(db), new AuditTrail(db), Gate(db), new SqlWriteTransaction(db));

    private static IStockWriteGate Gate(GHOSTDbContext db, int timeoutMilliseconds = StockWriteGate.TimeoutMilliseconds)
        => new StockWriteGate(db, new StocktakeOpenGuard(db), timeoutMilliseconds);

    /// <summary>A count that is open on the scratch database, started through the real handler.</summary>
    private static async Task<Guid> StartCountAsync(Guid admin)
    {
        await using var db = ScratchDb.NewContext();
        var started = await CountsFor(db).StartAsync(admin, actorIsAdmin: true);
        Assert.True(started.IsSuccess, started.Error);
        return started.Value!.Id;
    }

    /// <summary>
    /// Decides an open count without changing any balance: every line is counted at its snapshot quantity, so the approval
    /// applies no adjustment. Used to close a count so the next step of a test starts from a free gate.
    /// </summary>
    private static async Task ApproveWithoutAdjustmentsAsync(Guid stocktakeId, Guid admin)
    {
        await using var db = ScratchDb.NewContext();
        var count = await new StocktakeRepository(db).GetAsync(stocktakeId);
        Assert.NotNull(count);
        var counts = count!.Items.ToDictionary(i => i.ProductId, i => i.SystemQuantity);
        var handler = CountsFor(db);
        Assert.True((await handler.RecordCountsAsync(stocktakeId, admin, true, counts)).IsSuccess);
        Assert.True((await handler.SubmitAsync(stocktakeId, admin, true)).IsSuccess);
        var approved = await handler.ApproveAsync(stocktakeId, admin, "gate test");
        Assert.True(approved.IsSuccess, approved.Error);
    }

    private static CheckoutCommand Sale(Guid shiftId, Guid staff, Guid productId, decimal quantity, string key)
        => new(shiftId, staff, false, new[] { new SaleLineInput(productId, quantity) }, null, null, key);

    // ---------------------------------------------------------------- refusals leave no trace

    [ScratchFact]
    public async Task A_sale_during_an_open_count_is_refused_with_the_count_message_and_leaves_no_trace()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);
        var countId = await StartCountAsync(admin);
        var key = "ci-gate-sale-" + Guid.NewGuid().ToString("N");

        await using (var db = ScratchDb.NewContext())
        {
            var result = await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, key));
            Assert.False(result.IsSuccess);
            Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Sales.AnyAsync(s => s.IdempotencyKey == key));
            Assert.Equal(10m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == productId && m.Type == StockMovementType.Sale));
            Assert.False(await check.CashTransactions.AnyAsync(c => c.ShiftId == shiftId));
            // No Sale row is written, and the sale's own audit row is written in the same save, so neither exists.
        }

        // The same sale goes through once the count is decided: the refusal wrote nothing that would block it.
        await ApproveWithoutAdjustmentsAsync(countId, admin);
        await using (var db = ScratchDb.NewContext())
        {
            var after = await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, key));
            Assert.True(after.IsSuccess, after.Error);
            Assert.False(string.IsNullOrWhiteSpace(after.Value!.InvoiceNumber));
        }
    }

    [ScratchFact]
    public async Task A_receipt_during_an_open_count_is_refused_and_writes_no_stock()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 2);
        var supplier = "مورد-بوابة-" + Guid.NewGuid().ToString("N")[..8];
        await StartCountAsync(admin);

        await using (var db = ScratchDb.NewContext())
        {
            var result = await ReceiptsFor(db).CreateAsync(new CreateReceiptCommand(
                shiftId, admin, supplier, new[] { new ReceiptLineInput(productId, 5m, 4m, null) },
                IdempotencyKey: "ci-gate-receipt-" + Guid.NewGuid().ToString("N"), OnCredit: true));
            Assert.False(result.IsSuccess);
            Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.StockReceipts.AnyAsync(r => r.SupplierName == supplier));
            Assert.Equal(2m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == productId && m.Type == StockMovementType.Purchase));
        }
    }

    [ScratchFact]
    public async Task A_staff_take_during_an_open_count_is_refused_and_charges_nothing()
    {
        var (admin, staff, _) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 6);
        await StartCountAsync(admin);

        await using (var db = ScratchDb.NewContext())
        {
            var result = await ConsumptionsFor(db).RecordAsync(new RecordConsumptionCommand(
                staff, staff, productId, 1m, DateTimeOffset.UtcNow, "ci gate", "ci-gate-take-" + Guid.NewGuid().ToString("N")));
            Assert.False(result.IsSuccess);
            Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Set<StaffConsumption>().AnyAsync(c => c.ProductId == productId));
            Assert.Equal(6m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        }
    }

    [ScratchFact]
    public async Task A_refund_during_an_open_count_is_refused_and_leaves_the_sale_untouched()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);
        Guid saleId;
        await using (var db = ScratchDb.NewContext())
        {
            var sale = await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, productId, 2m, "ci-gate-refund-src-" + Guid.NewGuid().ToString("N")));
            Assert.True(sale.IsSuccess, sale.Error);
            saleId = sale.Value!.Id;
        }

        await StartCountAsync(admin);

        await using (var db = ScratchDb.NewContext())
        {
            var refund = await SalesFor(db).RefundAsync(saleId, admin, "ci gate", returnToStock: true, cashShiftId: null);
            Assert.False(refund.IsSuccess);
            Assert.Equal(IStocktakeOpenGuard.Message, refund.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == productId && m.Type == StockMovementType.SaleReturn));
            Assert.Equal(8m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
            Assert.NotEqual(SaleStatus.Refunded, await check.Sales.Where(s => s.Id == saleId).Select(s => s.Status).SingleAsync());
        }
    }

    [ScratchFact]
    public async Task A_manual_adjustment_during_an_open_count_is_refused_and_moves_no_stock()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 4);
        await StartCountAsync(admin);

        await using (var db = ScratchDb.NewContext())
        {
            var result = await InventoryFor(db).AdjustStockAsync(
                new AdjustStockCommand(productId, admin, shiftId, StockMovementType.Waste, 1m, null, "ci gate"), actorIsAdmin: true);
            Assert.False(result.IsSuccess);
            Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == productId && m.Type == StockMovementType.Waste));
            Assert.Equal(4m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        }
    }

    // ---------------------------------------------------------------- ordering, both directions

    [ScratchFact]
    public async Task A_count_start_waits_for_the_movement_in_flight_and_then_snapshots_the_committed_balance()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);

        // A movement is in flight: it holds the gate shared inside its own open transaction.
        await using var holder = ScratchDb.NewContext();
        await using var tx = await holder.Database.BeginTransactionAsync();
        var held = await Gate(holder).EnterAsync(StockWriteKind.Movement);
        Assert.True(held.Acquired, held.Error);

        // A start in that window cannot take the exclusive gate: it is refused with the busy message and writes no count.
        await using (var blocked = ScratchDb.NewContext())
        {
            var refused = await CountsFor(blocked, ShortTimeout).StartAsync(admin, actorIsAdmin: true);
            Assert.False(refused.IsSuccess);
            Assert.Equal(StockGateMessages.Busy, refused.Error);
        }

        // The sale itself commits, the gate is released, and only then does a start succeed, with the post-sale quantity.
        await using (var saleDb = ScratchDb.NewContext())
        {
            var sale = await SalesFor(saleDb).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, "ci-gate-order-" + Guid.NewGuid().ToString("N")));
            Assert.True(sale.IsSuccess, sale.Error);
        }
        await tx.CommitAsync();

        var countId = await StartCountAsync(admin);
        await using (var check = ScratchDb.NewContext())
        {
            var item = await check.Set<StocktakeItem>().SingleAsync(i => i.StocktakeId == countId && i.ProductId == productId);
            Assert.Equal(9m, item.SystemQuantity);
        }
    }

    [ScratchFact]
    public async Task A_movement_during_a_start_in_flight_is_refused_with_the_busy_message_and_writes_nothing()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);

        // A start is in flight: it holds the gate exclusive inside its own open transaction.
        await using var holder = ScratchDb.NewContext();
        await using var tx = await holder.Database.BeginTransactionAsync();
        var held = await Gate(holder).EnterAsync(StockWriteKind.CountStart);
        Assert.True(held.Acquired, held.Error);

        var key = "ci-gate-busy-" + Guid.NewGuid().ToString("N");
        await using (var db = ScratchDb.NewContext())
        {
            var refused = await SalesFor(db, ShortTimeout).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, key));
            Assert.False(refused.IsSuccess);
            Assert.Equal(StockGateMessages.Busy, refused.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Sales.AnyAsync(s => s.IdempotencyKey == key));
            Assert.Equal(10m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
            Assert.False(await check.CashTransactions.AnyAsync(c => c.ShiftId == shiftId));
        }

        // Once the start's transaction is gone the same sale goes through: a refusal never keeps the gate.
        await tx.RollbackAsync();
        await using (var db = ScratchDb.NewContext())
        {
            var after = await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, key));
            Assert.True(after.IsSuccess, after.Error);
        }
    }

    [ScratchFact]
    public async Task A_start_that_fails_releases_the_gate_so_the_next_sale_is_refused_by_the_count_and_not_by_the_lock()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);

        // One open count already exists, so the second start takes the exclusive gate and then fails on its own rule.
        var existing = await StartCountAsync(admin);
        await using (var db = ScratchDb.NewContext())
        {
            var second = await CountsFor(db).StartAsync(admin, actorIsAdmin: true);
            Assert.False(second.IsSuccess);
            Assert.Contains("already in progress", second.Error);
        }

        // If the failed start had kept the gate, this sale would come back with the busy message instead.
        await using (var db = ScratchDb.NewContext())
        {
            var refused = await SalesFor(db, ShortTimeout).CheckoutCashAsync(
                Sale(shiftId, staff, productId, 1m, "ci-gate-failed-start-" + Guid.NewGuid().ToString("N")));
            Assert.False(refused.IsSuccess);
            Assert.Equal(IStocktakeOpenGuard.Message, refused.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.Equal(1, await check.Stocktakes.CountAsync(s => s.Status == StocktakeStatus.Open));
            Assert.Equal(existing, await check.Stocktakes.Where(s => s.Status == StocktakeStatus.Open).Select(s => s.Id).SingleAsync());
        }
    }

    // ---------------------------------------------------------------- the lock timeout

    [ScratchFact]
    public async Task The_lock_timeout_returns_the_busy_message_and_writes_nothing()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);

        await using var holder = ScratchDb.NewContext();
        await using var tx = await holder.Database.BeginTransactionAsync();
        Assert.True((await Gate(holder).EnterAsync(StockWriteKind.CountStart)).Acquired);

        var key = "ci-gate-timeout-" + Guid.NewGuid().ToString("N");
        await using (var db = ScratchDb.NewContext())
        {
            var refused = await SalesFor(db, ShortTimeout).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, key));
            Assert.False(refused.IsSuccess);
            Assert.Equal(StockGateMessages.Busy, refused.Error);
            Assert.Contains("لم يتم تسجيل الحركة", refused.Error);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Sales.AnyAsync(s => s.IdempotencyKey == key));
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == productId));
            Assert.Equal(10m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        }
    }

    // ---------------------------------------------------------------- a movement that fails after the gate

    [ScratchFact]
    public async Task A_movement_that_fails_after_the_gate_leaves_no_partial_effect()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var plenty = await ScratchDb.SeedProductAsync(admin, 10m, stock: 10);
        var scarce = await ScratchDb.SeedProductAsync(admin, 10m, stock: 1);
        var key = "ci-gate-partial-" + Guid.NewGuid().ToString("N");

        await using (var db = ScratchDb.NewContext())
        {
            // The first line would succeed, the second cannot: the whole sale must fail with nothing written.
            var result = await SalesFor(db).CheckoutCashAsync(new CheckoutCommand(
                shiftId, staff, false, new[] { new SaleLineInput(plenty, 1m), new SaleLineInput(scarce, 5m) }, null, null, key));
            Assert.False(result.IsSuccess);
        }

        await using (var check = ScratchDb.NewContext())
        {
            Assert.False(await check.Sales.AnyAsync(s => s.IdempotencyKey == key));
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == plenty));
            Assert.False(await check.Set<StockMovement>().AnyAsync(m => m.ProductId == scarce));
            Assert.False(await check.CashTransactions.AnyAsync(c => c.ShiftId == shiftId));
            Assert.Equal(10m, await check.Products.Where(p => p.Id == plenty).Select(p => p.StockQuantity).SingleAsync());
            Assert.Equal(1m, await check.Products.Where(p => p.Id == scarce).Select(p => p.StockQuantity).SingleAsync());
        }
    }

    // ---------------------------------------------------------------- shared locks do not serialise

    /// <summary>Timing-dependent: two checkouts run concurrently and both must go through, which is what a shared gate buys.</summary>
    [ScratchFact]
    public async Task Parallel_sales_still_run_side_by_side_while_the_gate_is_shared()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var first = await ScratchDb.SeedProductAsync(admin, 10m, stock: 5);
        var second = await ScratchDb.SeedProductAsync(admin, 10m, stock: 5);

        var one = Task.Run(async () =>
        {
            await using var db = ScratchDb.NewContext();
            return await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, first, 1m, "ci-gate-par-a-" + Guid.NewGuid().ToString("N")));
        });
        var two = Task.Run(async () =>
        {
            await using var db = ScratchDb.NewContext();
            return await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, second, 1m, "ci-gate-par-b-" + Guid.NewGuid().ToString("N")));
        });
        var results = await Task.WhenAll(one, two);
        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error));

        await using var check = ScratchDb.NewContext();
        Assert.Equal(4m, await check.Products.Where(p => p.Id == first).Select(p => p.StockQuantity).SingleAsync());
        Assert.Equal(4m, await check.Products.Where(p => p.Id == second).Select(p => p.StockQuantity).SingleAsync());
    }

    /// <summary>
    /// Timing-dependent: a start and a sale are launched at the same instant, repeatedly. Whatever the scheduler does, the
    /// two can never both succeed with the count snapshotting the balance the sale then changed.
    /// </summary>
    [ScratchFact]
    public async Task A_start_and_a_sale_launched_together_never_overlap()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 5);
            var key = $"ci-gate-race-{attempt}-" + Guid.NewGuid().ToString("N");
            var start = Task.Run(async () =>
            {
                await using var db = ScratchDb.NewContext();
                return await CountsFor(db).StartAsync(admin, actorIsAdmin: true);
            });
            var sale = Task.Run(async () =>
            {
                await using var db = ScratchDb.NewContext();
                return await SalesFor(db).CheckoutCashAsync(Sale(shiftId, staff, productId, 1m, key));
            });
            await Task.WhenAll(start, sale);

            await using var check = ScratchDb.NewContext();
            var sold = await check.Sales.AnyAsync(s => s.IdempotencyKey == key);
            if (sold)
            {
                // A committed sale is only allowed if the count either did not start or snapshotted the post-sale balance.
                Assert.False(await check.Stocktakes.AnyAsync(s => s.Status == StocktakeStatus.Open
                    && s.Items.Any(i => i.ProductId == productId && i.SystemQuantity == 5m)));
            }
            else
            {
                Assert.Equal(IStocktakeOpenGuard.Message, sale.Result.Error);
            }

            // Close whatever the attempt opened so the next one starts from a free gate.
            var open = await check.Stocktakes.Where(s => s.Status == StocktakeStatus.Open).Select(s => s.Id).ToListAsync();
            foreach (var id in open)
                await ApproveWithoutAdjustmentsAsync(id, admin);
        }
    }
}

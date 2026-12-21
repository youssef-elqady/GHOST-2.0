using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Holds two requests of one race at the same point: after each has read the treasury cash-in balances, the last read the
/// pool total is computed from, and before either can write. The wait is bounded on purpose. On the current code both
/// requests read the same pool and the race is certain; on the fixed code the second request cannot reach the read until
/// the first commits, so the wait gives up after a few seconds instead of hanging the suite.
/// </summary>
internal sealed class PoolRendezvous
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(3);
    private readonly SemaphoreSlim _released = new(0);
    private readonly object _sync = new();
    private int _arrived;

    public int Arrived
    {
        get { lock (_sync) return _arrived; }
    }

    public async Task ArriveAsync(CancellationToken cancellationToken = default)
    {
        bool last;
        lock (_sync)
        {
            _arrived++;
            last = _arrived >= 2;
        }

        if (last)
        {
            _released.Release(2);
            return;
        }

        await _released.WaitAsync(MaxWait, cancellationToken);
    }
}

/// <summary>
/// The treasury repository of ONE request, with the rendezvous on its first read of the cash-in balances. Everything else
/// goes straight through: this is a test double, not a behaviour change.
/// </summary>
internal sealed class RendezvousTreasuryRepository : ITreasuryRepository
{
    private readonly ITreasuryRepository _inner;
    private readonly PoolRendezvous _rendezvous;
    private int _arrived;

    public RendezvousTreasuryRepository(ITreasuryRepository inner, PoolRendezvous rendezvous)
    {
        _inner = inner;
        _rendezvous = rendezvous;
    }

    public Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken cancellationToken = default)
        => _inner.GetLatestClosedShiftCashAsync(cancellationToken);

    public Task AddDrawAsync(TreasuryDraw draw, CancellationToken cancellationToken = default)
        => _inner.AddDrawAsync(draw, cancellationToken);

    public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default)
        => _inner.FindDrawByIdempotencyKeyAsync(key, cancellationToken);

    public Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken cancellationToken = default)
        => _inner.ListDrawsAsync(cancellationToken);

    public Task AddCashInAsync(TreasuryCashIn cashIn, CancellationToken cancellationToken = default)
        => _inner.AddCashInAsync(cashIn, cancellationToken);

    public Task<TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default)
        => _inner.FindCashInByIdempotencyKeyAsync(key, cancellationToken);

    public Task<IReadOnlyList<TreasuryCashIn>> ListCashInsAsync(CancellationToken cancellationToken = default)
        => _inner.ListCashInsAsync(cancellationToken);

    public async Task<IReadOnlyList<TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken cancellationToken = default)
    {
        var balances = await _inner.GetCashInBalancesAsync(cancellationToken);
        if (Interlocked.Exchange(ref _arrived, 1) == 0)
            await _rendezvous.ArriveAsync(cancellationToken);
        return balances;
    }
}

/// <summary>
/// Injects the failure the rollback test needs: the FIRST save that really wrote something goes through to the database,
/// and only then does the operation stop. That is the only shape that proves a rollback - a refusal that happens before
/// the first write proves nothing about what happens to rows that were already written.
/// </summary>
internal sealed class FailAfterFirstWriteUnitOfWork : IUnitOfWork
{
    private readonly IUnitOfWork _inner;
    private int _failed;

    public FailAfterFirstWriteUnitOfWork(IUnitOfWork inner) => _inner = inner;

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var written = await _inner.SaveChangesAsync(cancellationToken);
        if (written > 0 && Interlocked.Exchange(ref _failed, 1) == 0)
            throw new InvalidOperationException(
                "Injected failure: the first real write reached the database and the operation stops before it completes.");
        return written;
    }
}

/// <summary>
/// The single treasury lock the phase-1 design names, taken from outside the application: one connection, one explicit
/// transaction, <c>sp_getapplock</c> with the same resource name and owner the handlers use.
/// </summary>
internal static class TreasuryPoolLock
{
    internal const string Resource = "ghost:treasury:pool";

    internal static async Task<(bool Acquired, int ReturnCode, TimeSpan Waited)> TryAcquireAsync(int timeoutMilliseconds)
    {
        var started = Stopwatch.StartNew();
        await using var connection = new SqlConnection(ScratchDb.ConnectionString);
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout; SELECT @r;";
        command.Parameters.Add(new SqlParameter("@resource", Resource));
        command.Parameters.Add(new SqlParameter("@timeout", timeoutMilliseconds));
        var scalar = await command.ExecuteScalarAsync();
        started.Stop();
        var code = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        await transaction.RollbackAsync();
        return (code is 0 or 1, code, started.Elapsed);
    }
}

/// <summary>
/// The rollback half of the treasury baseline, on a real SQL Server (scratch database only). Two tests here are the ones
/// that matter: an operation refused before it writes anything, and an operation that fails AFTER its first real write.
/// The second is the only one that can prove a rollback - and it proves four things at once: no partial rows in
/// TreasuryDraws, TreasuryDrawParts, CashTransactions or AuditLogs; the data back to its prior state; the treasury lock
/// released; and a second session able to complete a valid operation afterwards.
///
/// None of this has been executed locally: this machine has no .NET SDK and no SQL Server, so CI is the first run.
/// </summary>
public sealed class TreasuryFailureInjectionSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public TreasuryFailureInjectionSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db, IUnitOfWork? unitOfWork = null)
        => new(new ShiftRepository(db), new TreasuryRepository(db), unitOfWork ?? new UnitOfWork(db), new AuditTrail(db),
            new SqlWriteTransaction(db));

    private static string NewKey(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private static async Task CloseShiftAsync(Guid shiftId, decimal countedCash)
    {
        await using var db = ScratchDb.NewContext();
        var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
        shift.Close(countedCash, "CI: counted at close");
        await db.SaveChangesAsync();
    }

    private static async Task<decimal> PoolTotalAsync()
    {
        await using var db = ScratchDb.NewContext();
        var pool = await TreasuryFor(db).GetPoolAsync();
        Assert.True(pool.IsSuccess, pool.Error);
        return pool.Value!.PoolTotal;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T6 - refused before anything is written (the plan's own T6)
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T6_a_collection_larger_than_the_pool_writes_nothing_and_leaves_the_lock_free()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        await CloseShiftAsync(shiftId, 1000m);

        var poolBefore = await PoolTotalAsync();
        var key = NewKey("t6");
        var tooMuch = poolBefore + 100m;

        await using (var db = ScratchDb.NewContext())
        {
            var result = await TreasuryFor(db).CollectAsync(new CollectFromTreasuryCommand(admin, tooMuch, "CI: مبلغ أكبر من المتاح", key));
            Assert.False(result.IsSuccess);
            _output.WriteLine("refused with: " + result.Error);
        }

        await using var check = ScratchDb.NewContext();
        var draws = await check.Set<TreasuryDraw>().AsNoTracking().CountAsync(d => d.IdempotencyKey == key);
        var parts = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .CountAsync(p => p.ShiftId == shiftId && !p.ShiftWasOpen);

        Assert.Equal(0, draws);
        Assert.Equal(0, parts);
        Assert.Equal(poolBefore, await PoolTotalAsync());

        // A refusal must not keep the treasury lock either: the next request has to be able to take it at once.
        var lockAttempt = await TreasuryPoolLock.TryAcquireAsync(2000);
        _output.WriteLine($"lock after the refusal: acquired={lockAttempt.Acquired} code={lockAttempt.ReturnCode} after {lockAttempt.Waited.TotalMilliseconds:N0} ms");
        Assert.True(lockAttempt.Acquired, "the treasury lock was still held after a refused collection");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T6b - fails AFTER the first real write, and the four proofs the owner asked for
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T6b_a_failure_after_the_first_real_write_leaves_no_partial_rows_and_frees_the_lock()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        await CloseShiftAsync(shiftId, 1000m);

        var poolBefore = await PoolTotalAsync();
        var key = NewKey("t6b");
        var reason = "CI failure injection " + Guid.NewGuid().ToString("N");
        var failed = false;

        await using (var db = ScratchDb.NewContext())
        {
            var handler = TreasuryFor(db, new FailAfterFirstWriteUnitOfWork(new UnitOfWork(db)));
            try
            {
                await handler.CollectAsync(new CollectFromTreasuryCommand(admin, 400m, reason, key));
            }
            catch (InvalidOperationException exception)
            {
                failed = true;
                _output.WriteLine("the operation stopped with: " + exception.Message);
            }
        }

        Assert.True(failed, "the injected failure never fired, so this test proved nothing");

        await using var check = ScratchDb.NewContext();
        // (1) No partial rows in any of the four tables this movement writes to.
        var draws = await check.Set<TreasuryDraw>().AsNoTracking().CountAsync(d => d.IdempotencyKey == key);
        var parts = await check.Set<TreasuryDrawPart>().AsNoTracking().CountAsync(p => p.ShiftId == shiftId);
        var cashRows = await check.CashTransactions.AsNoTracking().CountAsync(c => c.IdempotencyKey != null && c.IdempotencyKey.Contains(key));
        var auditRows = await check.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "Treasury.OwnerCollected" && a.NewValues != null && a.NewValues.Contains(reason));

        // (2) The data is back to what it was.
        var poolAfter = await PoolTotalAsync();
        var shift = await check.Shifts.AsNoTracking().SingleAsync(s => s.Id == shiftId);

        _output.WriteLine($"draws={draws} parts={parts} cashRows={cashRows} auditRows={auditRows} poolBefore={poolBefore} poolAfter={poolAfter} expectedCash={shift.ExpectedCash} actualCash={shift.ActualCash}");

        Assert.Equal(0, draws);
        Assert.Equal(0, parts);
        Assert.Equal(0, cashRows);
        Assert.Equal(0, auditRows);
        Assert.Equal(poolBefore, poolAfter);
        Assert.Equal(1000m, shift.ActualCash ?? -1m);

        // (3) The treasury lock was released.
        var lockAttempt = await TreasuryPoolLock.TryAcquireAsync(2000);
        _output.WriteLine($"lock after the failure: acquired={lockAttempt.Acquired} code={lockAttempt.ReturnCode} after {lockAttempt.Waited.TotalMilliseconds:N0} ms");
        Assert.True(lockAttempt.Acquired, "the treasury lock was still held after the failed collection");

        // (4) A second session can complete a valid operation straight afterwards.
        await using (var second = ScratchDb.NewContext())
        {
            var result = await TreasuryFor(second).CollectAsync(new CollectFromTreasuryCommand(admin, 300m, "CI: بعد الفشل", NewKey("t6b-next")));
            Assert.True(result.IsSuccess, result.Error);
        }

        var poolFinal = await PoolTotalAsync();
        _output.WriteLine($"pool after the valid collection: {poolFinal}");
        Assert.Equal(poolBefore - 300m, poolFinal);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T-P5 - P5 rejecting a treasury-paid receipt when the status update fails
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task TP5_a_rejected_treasury_paid_receipt_leaves_no_orphan_cash_in_when_the_save_fails()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);

        // A receipt paid from the treasury: the money leaves the pool now, and rejecting it has to put it back.
        Guid receiptId;
        await using (var db = ScratchDb.NewContext())
        {
            var receipts = new StockReceiptHandler(
                new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db), treasury: TreasuryFor(db));
            var created = await receipts.CreateAsync(new CreateReceiptCommand(
                shiftId, admin, "مورد رفض", new[] { new ReceiptLineInput(productId, 4m, 100m, null) },
                IdempotencyKey: NewKey("tp5"), PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
            Assert.True(created.IsSuccess, created.Error);
            receiptId = created.Value!.Id;
        }

        var key = $"receipt-reject:{receiptId}";
        var failed = false;

        await using (var db = ScratchDb.NewContext())
        {
            var unit = new FailAfterFirstWriteUnitOfWork(new UnitOfWork(db));
            var receipts = new StockReceiptHandler(
                new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                unit, new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db), treasury: TreasuryFor(db, unit));
            try
            {
                await receipts.RejectAsync(new RejectReceiptCommand(
                    receiptId, admin, "CI: رفض مع فشل مصطنع", ReceiptRejectionOutcome.ReverseCash, null));
            }
            catch (InvalidOperationException exception)
            {
                failed = true;
                _output.WriteLine("the rejection stopped with: " + exception.Message);
            }
        }

        Assert.True(failed, "the injected failure never fired, so this test proved nothing");

        await using var check = ScratchDb.NewContext();
        var cashIns = await check.Set<TreasuryCashIn>().AsNoTracking().CountAsync(c => c.IdempotencyKey == key);
        var receipt = await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId);

        _output.WriteLine($"cash-in rows for {key}: {cashIns}; receipt status: {receipt.Status}");

        // The money never came back and the receipt never moved: a rejection that fails must not leave the treasury
        // holding a return for a receipt that is still standing.
        Assert.Equal(0, cashIns);
        Assert.Equal(StockReceiptStatus.Approved, receipt.Status);
    }
}

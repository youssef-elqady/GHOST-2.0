using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sales;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>Proof for the deadlock protocol (docs/design/DEADLOCK-1205-DESIGN-AR.md): real 1205 detection and a whole-operation retry.</summary>
public sealed class DeadlockProtocolSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public DeadlockProtocolSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    /// <summary>Makes the first Shift lock of the first attempt fail like a deadlock victim (SQL already rolled the transaction back).</summary>
    private sealed class VictimOnce : IWriteTransaction
    {
        private readonly SqlWriteTransaction _inner;
        private readonly int[] _calls;
        public VictimOnce(SqlWriteTransaction inner, int[] calls) { _inner = inner; _calls = calls; }
        public Task BeginAsync(CancellationToken ct = default) => _inner.BeginAsync(ct);
        public Task<KeyLockResult> AcquireKeyLockAsync(string resource, CancellationToken ct = default) => _inner.AcquireKeyLockAsync(resource, ct);
        public async Task LockShiftAsync(Guid shiftId, CancellationToken ct = default)
        {
            await _inner.LockShiftAsync(shiftId, ct);
            if (Interlocked.Increment(ref _calls[0]) == 1)
                throw new GHOST.Application.Common.Exceptions.RetryableDeadlockException("test: victim after the Shift lock");
        }
        public Task LockProductsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => _inner.LockProductsAsync(ids, ct);
        public Task CommitAsync(CancellationToken ct = default) => _inner.CommitAsync(ct);
        public Task RollbackAsync() => _inner.RollbackAsync();
    }

    [ScratchFact]
    public async Task Victim_of_a_deadlock_is_retried_as_a_whole_and_the_invoice_exists_once()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);
        var key = "dl-retry-" + Guid.NewGuid();
        var calls = new int[1];
        var retries = new System.Collections.Concurrent.ConcurrentBag<DeadlockRetryEvent>();

        var result = await ScratchDb.CheckoutWithRetryAsync(
            new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(productId, 3) }, null, null, key),
            retries,
            db => new VictimOnce(new SqlWriteTransaction(db), calls));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Single(retries);
        Assert.Equal(2, calls[0]);
        await using var check = ScratchDb.NewContext();
        Assert.Equal(1, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
        Assert.Equal(1, await check.CashTransactions.CountAsync(c => c.ShiftId == shiftId && c.Type == CashTransactionType.SaleCash));
        Assert.Equal(1, await check.StockMovements.CountAsync(m => m.ProductId == productId && m.Type == StockMovementType.Sale));
        Assert.Equal(7m, await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
        _output.WriteLine($"victim-once: retries={retries.Count}; sales=1; cashRows=1; stockRows=1; stockLeft=7");
    }

    /// <summary>A real SQL Server deadlock (two connections, global temp tables in tempdb, nothing in a GHOST database).</summary>
    [ScratchFact]
    public async Task A_real_1205_is_recognised_as_a_deadlock_and_nothing_else_is()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        string a = "##dl_a_" + suffix, b = "##dl_b_" + suffix;
        await using var setup = new SqlConnection(ScratchDb.ConnectionString);
        await setup.OpenAsync();
        await using (var cmd = setup.CreateCommand())
        {
            cmd.CommandText = $"CREATE TABLE {a}(id int PRIMARY KEY, v int); INSERT {a} VALUES (1,0); CREATE TABLE {b}(id int PRIMARY KEY, v int); INSERT {b} VALUES (1,0);";
            await cmd.ExecuteNonQueryAsync();
        }

        async Task<Exception?> Worker(string first, string second, TaskCompletionSource gate1, TaskCompletionSource gate2)
        {
            await using var c = new SqlConnection(ScratchDb.ConnectionString);
            await c.OpenAsync();
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync();
            try
            {
                await using (var u1 = c.CreateCommand()) { u1.Transaction = tx; u1.CommandText = $"UPDATE {first} SET v = v + 1"; await u1.ExecuteNonQueryAsync(); }
                gate1.SetResult();
                await gate2.Task;
                await using (var u2 = c.CreateCommand()) { u2.Transaction = tx; u2.CommandText = $"UPDATE {second} SET v = v + 1"; await u2.ExecuteNonQueryAsync(); }
                await tx.CommitAsync();
                return null;
            }
            catch (Exception exception)
            {
                try { await tx.RollbackAsync(); } catch (Exception) { }
                return exception;
            }
        }

        var g1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var g2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t1 = Worker(a, b, g1, g2);
        var t2 = Worker(b, a, g2, g1);
        var errors = (await Task.WhenAll(t1, t2)).Where(e => e is not null).ToList();

        var victim = Assert.Single(errors);
        Assert.True(DeadlockRetry.IsDeadlock(victim!), victim!.ToString());
        Assert.IsType<SqlException>(victim);
        Assert.Equal(1205, ((SqlException)victim).Number);
        Assert.True(DeadlockRetry.IsDeadlock(new DbUpdateException("wrapped", victim)));
        Assert.False(DeadlockRetry.IsDeadlock(new InvalidOperationException("other")));
        _output.WriteLine("real SQL Server deadlock produced and recognised: error 1205");
    }
}

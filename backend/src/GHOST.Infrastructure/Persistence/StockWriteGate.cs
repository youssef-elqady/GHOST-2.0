using System.Data;
using System.Globalization;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Application.Common.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// The stocktake gate on SQL Server: a named application lock plus the open-count check, in that order.
///
/// The lock is taken on the transaction that is already open on this context, and it is owned by that transaction, so it
/// is released by its COMMIT or ROLLBACK and never by a hand release. This is the same shape as
/// <see cref="SqlTreasuryPoolGuard"/>: a lock that has to be taken inside somebody else's transaction reads the ambient
/// transaction from the context instead of holding one of its own.
///
/// Shared for a movement, exclusive for a count start. On a provider without transactions and application locks (the
/// in-memory provider the unit tests use) the lock step is skipped and only the open-count check remains, which is why the
/// race itself is proven on SQL Server and not in memory.
/// </summary>
public sealed class StockWriteGate : IStockWriteGate
{
    /// <summary>
    /// How long a movement waits for the gate. A count start holds it only while it reads the tracked products and inserts
    /// their lines, so a few seconds is already generous; past it the sale is refused and the cashier retries rather than
    /// waiting on a screen with no answer.
    /// </summary>
    public const int TimeoutMilliseconds = 5_000;

    private readonly GHOSTDbContext _db;
    private readonly IStocktakeOpenGuard _guard;
    private readonly int _timeoutMilliseconds;

    public StockWriteGate(GHOSTDbContext db, IStocktakeOpenGuard guard, int timeoutMilliseconds = TimeoutMilliseconds)
    {
        _db = db;
        _guard = guard;
        _timeoutMilliseconds = timeoutMilliseconds;
    }

    public async Task<StockGateResult> EnterAsync(StockWriteKind kind, CancellationToken cancellationToken = default)
    {
        if (_db.Database.IsRelational())
        {
            var transaction = _db.Database.CurrentTransaction
                ?? throw new InvalidOperationException(
                    "The stock gate must be entered inside an open write transaction: its lock is owned by that transaction.");

            var mode = kind == StockWriteKind.CountStart ? "Exclusive" : "Shared";
            if (await AcquireAsync(transaction.GetDbTransaction(), mode, cancellationToken) == KeyLockResult.TimedOut)
                return StockGateResult.Refused(StockGateMessages.Busy);
        }

        // A count start must not refuse itself: the rule it needs is "no other count", which the start checks inside the
        // same transaction after taking the exclusive lock.
        if (kind == StockWriteKind.Movement && await _guard.IsAnyOpenAsync(cancellationToken))
            return StockGateResult.Refused(IStocktakeOpenGuard.Message);

        return StockGateResult.Ok;
    }

    private async Task<KeyLockResult> AcquireAsync(System.Data.Common.DbTransaction transaction, string mode, CancellationToken cancellationToken)
    {
        var command = _db.Database.GetDbConnection().CreateCommand();
        await using var _ = command as IAsyncDisposable;
        command.Transaction = transaction;
        command.CommandText =
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @resource, @LockMode = @mode, @LockOwner = 'Transaction', @LockTimeout = @timeout; SELECT @r;";

        var resourceParameter = command.CreateParameter();
        resourceParameter.ParameterName = "@resource";
        resourceParameter.Value = IdempotencyLockNames.StocktakeGate;
        command.Parameters.Add(resourceParameter);

        var modeParameter = command.CreateParameter();
        modeParameter.ParameterName = "@mode";
        modeParameter.Value = mode;
        command.Parameters.Add(modeParameter);

        var timeoutParameter = command.CreateParameter();
        timeoutParameter.ParameterName = "@timeout";
        timeoutParameter.Value = TimeoutMilliseconds;
        command.Parameters.Add(timeoutParameter);

        var scalar = await command.ExecuteScalarAsync(cancellationToken);
        var code = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        return code switch
        {
            0 or 1 => KeyLockResult.Acquired,
            -1 => KeyLockResult.TimedOut,
            -3 => throw new RetryableDeadlockException("The stocktake gate was chosen as a deadlock victim (sp_getapplock -3)."),
            -2 => throw new OperationCanceledException("The stocktake gate request was canceled (sp_getapplock -2)."),
            _ => throw new InvalidOperationException($"sp_getapplock on the stocktake gate failed with code {code}."),
        };
    }
}

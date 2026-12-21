using System.Data;
using System.Globalization;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// SQL Server implementation of <see cref="IWriteTransaction"/> on one DbContext. Plain READ COMMITTED, no database setting is
/// changed (RCSI stays off). Locks are taken explicitly, in a fixed order, before anything is written.
/// </summary>
public sealed class SqlWriteTransaction : IWriteTransaction, IAsyncDisposable
{
    /// <summary>10 seconds, as approved.</summary>
    public const int KeyLockTimeoutMilliseconds = 10_000;

    private readonly GHOSTDbContext _db;
    private IDbContextTransaction? _transaction;

    public SqlWriteTransaction(GHOSTDbContext db) => _db = db;

    /// <summary>The in-memory provider answers a transaction with a no-op, and its connection cannot run sp_getapplock.</summary>
    public bool SupportsLocks => _db.Database.IsRelational();

    /// <summary>One operation, one transaction: a nested money call joins the open one instead of starting a second.</summary>
    public bool IsOpen => _transaction is not null;

    public async Task BeginAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("A write transaction is already open on this context.");
        _transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
    }

    public async Task<KeyLockResult> AcquireKeyLockAsync(string resource, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var command = _db.Database.GetDbConnection().CreateCommand();
        await using var _ = command as IAsyncDisposable;
        command.Transaction = _transaction!.GetDbTransaction();
        command.CommandText =
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout; SELECT @r;";
        var resourceParameter = command.CreateParameter();
        resourceParameter.ParameterName = "@resource";
        resourceParameter.Value = resource;
        command.Parameters.Add(resourceParameter);
        var timeoutParameter = command.CreateParameter();
        timeoutParameter.ParameterName = "@timeout";
        timeoutParameter.Value = KeyLockTimeoutMilliseconds;
        command.Parameters.Add(timeoutParameter);

        var scalar = await command.ExecuteScalarAsync(cancellationToken);
        return Interpret(Convert.ToInt32(scalar, CultureInfo.InvariantCulture));
    }

    /// <summary>Every sp_getapplock return code is handled explicitly. -3 is a return code, not a SqlException.</summary>
    public static KeyLockResult Interpret(int returnCode) => returnCode switch
    {
        0 or 1 => KeyLockResult.Acquired,          // granted now / granted after waiting
        -1 => KeyLockResult.TimedOut,              // timeout: nothing was written
        -3 => throw new RetryableDeadlockException("The application lock request was chosen as a deadlock victim (sp_getapplock -3)."),
        -2 => throw new OperationCanceledException("The application lock request was canceled (sp_getapplock -2)."),
        _ => throw new InvalidOperationException($"sp_getapplock failed with code {returnCode}."),
    };

    public async Task LockShiftAsync(Guid shiftId, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        await _db.Database.ExecuteSqlRawAsync(
            "SELECT [Id] FROM [dbo].[Shifts] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {0}", new object[] { shiftId }, cancellationToken);
    }

    public async Task LockProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        // One statement per row so the order is the order of this loop, not whatever plan the optimizer picks for IN (...).
        foreach (var id in productIds.Distinct().OrderBy(i => i))
            await _db.Database.ExecuteSqlRawAsync(
                "SELECT [Id] FROM [dbo].[Products] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {0}", new object[] { id }, cancellationToken);
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var transaction = _transaction!;
        _transaction = null;
        try { await transaction.CommitAsync(cancellationToken); }
        finally { await transaction.DisposeAsync(); }
    }

    public async Task RollbackAsync()
    {
        var transaction = _transaction;
        _transaction = null;
        if (transaction is null)
            return;
        try { await transaction.RollbackAsync(); }
        catch (Exception) { /* the server may already have ended it (deadlock victim); nothing is left to roll back */ }
        finally
        {
            try { await transaction.DisposeAsync(); } catch (Exception) { }
        }
    }

    public ValueTask DisposeAsync() => new(RollbackAsync());

    private void EnsureOpen()
    {
        if (_transaction is null)
            throw new InvalidOperationException("No write transaction is open.");
    }
}

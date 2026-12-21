using System.Data;
using System.Globalization;
using GHOST.Application.Cash;
using GHOST.Application.Common.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// The state of the treasury pool lock an operation in flight holds on one database context.
/// One context is one operation, so the hold is per context: the outermost money path takes the lock and commits, and
/// everything it calls joins it.
/// </summary>
internal sealed class TreasuryPoolGuardState
{
    /// <summary>How many holds are open on this context. The outermost one owns the commit.</summary>
    internal int Depth;

    /// <summary>
    /// The transaction this lock opened, or null when it joined a transaction the operation had already started (a
    /// stock receipt, a sale). Null means the owner of that transaction commits, so this hold never commits anything.
    /// </summary>
    internal IDbContextTransaction? OwnedTransaction;
}

/// <summary>
/// The treasury pool lock, taken with <c>sp_getapplock</c> as an exclusive lock owned by the transaction the movement
/// will commit in. It is the first thing a money path takes, before any shift row or product row is touched, so the
/// whole application has one lock order: the operation's own key lock, then the treasury, then shifts by ascending Id,
/// then products (docs/design/DEADLOCK-1205-DESIGN-AR.md, section 3).
///
/// Why it works: the lock is released by the transaction ending, so the pool cannot be read by a second request until
/// the first one's movement is committed. Two requests that both saw a drawer holding 1000 can no longer both take 700
/// out of it - the second reads 300 and is refused.
///
/// A refused or failed operation rolls its transaction back, which releases the lock: a refusal never keeps the pool.
/// </summary>
public sealed class SqlTreasuryPoolGuard : ITreasuryPoolGuardHost
{
    /// <summary>
    /// 10 seconds, the same figure as the idempotency key lock: a request that cannot get the pool within it is told to
    /// send the same request again, and is never queued behind another movement forever.
    /// </summary>
    public const int TimeoutMilliseconds = 10_000;

    private readonly GHOSTDbContext _db;

    public SqlTreasuryPoolGuard(GHOSTDbContext db) => _db = db;

    public async Task<ITreasuryPoolLease> AcquireTreasuryPoolAsync(CancellationToken cancellationToken = default)
    {
        // The in-memory provider has no transactions and no application locks, so there is nothing to serialise there.
        if (!_db.Database.IsRelational())
            return NoTreasuryPoolLease.Instance;

        var held = _db.TreasuryPoolGuard;
        if (held is { Depth: > 0 })
        {
            held.Depth++;
            return new Lease(this, joined: true);
        }

        var state = new TreasuryPoolGuardState { Depth = 1 };
        _db.TreasuryPoolGuard = state;
        try
        {
            // The lock belongs to the operation's own transaction and is released by its COMMIT or ROLLBACK (owner,
            // 21 Dec 2026). There is no transaction of this guard's own: one that opened its own would be committed by
            // nobody when the caller had no write transaction, and the movement would report success while being rolled
            // back. A path that reaches here without a transaction is a defect and says so.
            if (_db.Database.CurrentTransaction is null)
                throw new InvalidOperationException(
                    "The treasury pool lock must be taken inside the operation's write transaction (IWriteTransaction.BeginAsync), because that transaction's COMMIT is what releases it.");

            var code = await TakeAppLockAsync(cancellationToken);
            switch (code)
            {
                case 0: // granted at once
                case 1: // granted after waiting
                    return new Lease(this, joined: false);

                case -1: // timeout: nothing was written, and the caller refuses the request
                    await ReleaseAsync(commit: false, CancellationToken.None);
                    return NotAcquiredTreasuryPoolLease.Instance;

                case -3: // chosen as a deadlock victim: a return code, not a SqlException
                    throw new RetryableDeadlockException(
                        "The treasury pool lock request was chosen as a deadlock victim (sp_getapplock -3).");

                case -2:
                    throw new OperationCanceledException("The treasury pool lock request was canceled (sp_getapplock -2).");

                default:
                    throw new InvalidOperationException($"sp_getapplock failed with code {code}.");
            }
        }
        catch
        {
            await ReleaseAsync(commit: false, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Every sp_getapplock return code is read explicitly; the caller decides what each one means.</summary>
    private async Task<int> TakeAppLockAsync(CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText =
            "DECLARE @r int; EXEC @r = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout; SELECT @r;";

        var resource = command.CreateParameter();
        resource.ParameterName = "@resource";
        resource.Value = TreasuryPoolGuard.Resource;
        command.Parameters.Add(resource);

        var timeout = command.CreateParameter();
        timeout.ParameterName = "@timeout";
        timeout.Value = TimeoutMilliseconds;
        command.Parameters.Add(timeout);

        var scalar = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Ends this operation's hold: commits the movement when the operation says so, rolls it back otherwise. A hold that
    /// joined someone else's transaction releases nothing here, because that transaction's owner decides.
    /// </summary>
    internal async Task ReleaseAsync(bool commit, CancellationToken cancellationToken)
    {
        var state = _db.TreasuryPoolGuard;
        if (state is null)
            return; // already released: a rollback that runs twice must not touch a transaction twice

        _db.TreasuryPoolGuard = null;
        state.Depth = 0;
        var transaction = state.OwnedTransaction;
        state.OwnedTransaction = null;
        if (transaction is null)
            return; // riding a transaction this hold did not open

        try
        {
            if (commit)
                await transaction.CommitAsync(cancellationToken);
            else
                await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception) when (!commit)
        {
            // The rollback failed (the connection is already gone). Nothing was committed, and disposing the transaction
            // below ends it; the operation is failing anyway and must not be hidden by this second failure.
        }
        finally
        {
            await transaction.DisposeAsync();
        }
    }

    /// <summary>A joined hold ending: the owner's own hold still keeps the lock, so only the depth moves.</summary>
    internal void Leave()
    {
        var state = _db.TreasuryPoolGuard;
        if (state is { Depth: > 0 })
            state.Depth--;
    }

    private sealed class Lease : ITreasuryPoolLease
    {
        private readonly SqlTreasuryPoolGuard _guard;
        private readonly bool _joined;
        private int _ended;

        internal Lease(SqlTreasuryPoolGuard guard, bool joined)
        {
            _guard = guard;
            _joined = joined;
        }

        public bool Acquired => true;

        public async Task CompleteAsync(CancellationToken cancellationToken = default)
        {
            // The pool lock is transaction-owned (owner, 21 Dec 2026): the COMMIT or the ROLLBACK of the transaction that
            // holds it is what releases it, never a call from the code path. A hold that joined another operation's
            // transaction therefore must not commit or release anything, and reaching here is a programming error rather
            // than a harmless no-op - that no-op is what let a hand release sit unnoticed in two money paths.
            if (_joined)
                throw new InvalidOperationException(
                    "The treasury pool lock is owned by the operation's transaction. Commit it with IWriteTransaction.CommitAsync; do not release it by hand.");
            if (Interlocked.Exchange(ref _ended, 1) == 1)
                return;
            await _guard.ReleaseAsync(commit: true, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            if (_joined)
            {
                _guard.Leave();
                return;
            }

            if (Interlocked.Exchange(ref _ended, 1) == 1)
                return;
            await _guard.ReleaseAsync(commit: false, CancellationToken.None);
        }
    }
}

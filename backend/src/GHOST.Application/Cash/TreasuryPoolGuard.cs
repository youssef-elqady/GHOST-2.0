namespace GHOST.Application.Cash;

/// <summary>
/// The one treasury pool lock (owner-approved phase-1 design, 18 Dec 2026). Every path that reads the pool and then
/// writes the cash that read authorises takes this lock first, holds it across the write, and releases it only when the
/// movement is committed. That is what turns "check what the pool holds, then take the money" into one serialised unit,
/// so two requests can never take the same cash twice: the second one reads the pool after the first has committed.
///
/// The lock belongs to the operation, not to a single method: whoever opens it owns the commit, and everything that
/// operation calls joins the same hold instead of opening a second one.
/// </summary>
public interface ITreasuryPoolGuardHost
{
    /// <summary>
    /// Takes the pool lock for the operation in flight on this host's database context. A call made while the same
    /// operation already holds it joins that hold and commits nothing of its own.
    /// </summary>
    Task<ITreasuryPoolLease> AcquireTreasuryPoolAsync(CancellationToken cancellationToken = default);
}

/// <summary>One operation's hold on the treasury pool lock.</summary>
public interface ITreasuryPoolLease : IAsyncDisposable
{
    /// <summary>
    /// False when the lock was not granted within the timeout. Nothing was written, and the caller must refuse the
    /// request and ask for a retry with the same idempotency key.
    /// </summary>
    bool Acquired { get; }

    /// <summary>
    /// Commits the movement this hold protects. Called once by the operation that took the lock, after its last save.
    /// A hold that is disposed without this is rolled back.
    /// </summary>
    Task CompleteAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The hold used when there is nothing to serialise: a store without a relational database (the in-memory provider has
/// no transactions and no application locks), or a handler built without a guard host in an older test.
/// </summary>
public sealed class NoTreasuryPoolLease : ITreasuryPoolLease
{
    public static readonly NoTreasuryPoolLease Instance = new();

    private NoTreasuryPoolLease() { }

    public bool Acquired => true;

    public Task CompleteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The hold for a lock that was not granted: nothing was written and there is nothing to release.</summary>
public sealed class NotAcquiredTreasuryPoolLease : ITreasuryPoolLease
{
    public static readonly NotAcquiredTreasuryPoolLease Instance = new();

    private NotAcquiredTreasuryPoolLease() { }

    public bool Acquired => false;

    public Task CompleteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public static class TreasuryPoolGuard
{
    /// <summary>
    /// The one resource name every money path uses. The SQL Server suite takes the same name from outside the
    /// application, so a lock that was silently not taken shows up as a failing test instead of as lost cash.
    /// </summary>
    public const string Resource = "ghost:treasury:pool";

    /// <summary>What a request is told when another movement held the pool for longer than the lock timeout.</summary>
    public const string BusyMessage =
        "Another cash movement was being recorded at the same moment. Nothing was written; send the same request again with the same idempotency key.";

    /// <summary>
    /// Takes the pool lock through whichever of the handler's own dependencies can host it. Null means the store has no
    /// pool to guard (an in-memory unit test), and the hold is a no-op.
    /// </summary>
    public static Task<ITreasuryPoolLease> AcquireAsync(
        ITreasuryPoolGuardHost? host,
        CancellationToken cancellationToken = default)
        => host is null
            ? Task.FromResult<ITreasuryPoolLease>(NoTreasuryPoolLease.Instance)
            : host.AcquireTreasuryPoolAsync(cancellationToken);
}

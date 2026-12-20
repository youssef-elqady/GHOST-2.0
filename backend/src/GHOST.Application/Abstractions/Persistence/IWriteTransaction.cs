namespace GHOST.Application.Abstractions.Persistence;

public enum KeyLockResult
{
    Acquired,
    /// <summary>The lock was not granted in time. Nothing was written; the caller must ask the client to retry with the same idempotency key.</summary>
    TimedOut,
}

/// <summary>
/// One explicit database transaction for a money or stock write, plus the locks that keep every writer on the same order
/// (docs/design/DEADLOCK-1205-DESIGN-AR.md, section 3): key lock, then Shift, then Products by ascending Id.
/// The instance is bound to one DbContext (one attempt). It never retries by itself.
/// </summary>
public interface IWriteTransaction
{
    Task BeginAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Transaction-scoped application lock on the idempotency key. Timeout 10 seconds. A deadlock-victim result is raised as
    /// <see cref="GHOST.Application.Common.Exceptions.RetryableDeadlockException"/>; any other failure result is an error.
    /// </summary>
    Task<KeyLockResult> AcquireKeyLockAsync(string resource, CancellationToken cancellationToken = default);

    /// <summary>UPDLOCK on the one Shift row. Call after the key lock and before Products.</summary>
    Task LockShiftAsync(Guid shiftId, CancellationToken cancellationToken = default);

    /// <summary>UPDLOCK on each Product row, one statement per row, in ascending Id order.</summary>
    Task LockProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);

    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>Rolls back when the transaction is still open. Safe to call at any time and more than once.</summary>
    Task RollbackAsync();
}

/// <summary>Used when no real transaction service is supplied (older unit tests): every call does nothing.</summary>
public sealed class NoWriteTransaction : IWriteTransaction
{
    public static readonly NoWriteTransaction Instance = new();
    public Task BeginAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<KeyLockResult> AcquireKeyLockAsync(string resource, CancellationToken cancellationToken = default) => Task.FromResult(KeyLockResult.Acquired);
    public Task LockShiftAsync(Guid shiftId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task LockProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RollbackAsync() => Task.CompletedTask;
}

public static class IdempotencyLockNames
{
    /// <summary>Same key in any letter case or with outer spaces gets the same lock (the unique index is not case sensitive on the default collation).</summary>
    private static string Digest(string key)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(key.Trim().ToUpperInvariant())));

    public static string Sale(string key) => "ghost:idem:sale:" + Digest(key);

    public static string StockReceipt(Guid createdById, string key) => FormattableString.Invariant($"ghost:idem:receipt:{createdById:N}:") + Digest(key);

    /// <summary>
    /// One lock per receipt's payments (QA-AX03, owner 20 Dec 2026). The rejection and the payment both take it before
    /// they read anything, so a payment can never slip in between the check and the write, and a payment that waited for
    /// a rejection sees the receipt already rejected. It names the receipt, not the supplier: the rule is per receipt.
    /// </summary>
    public static string StockReceiptPayments(Guid receiptId) => "ghost:receipt:payments:" + receiptId.ToString("N");
}

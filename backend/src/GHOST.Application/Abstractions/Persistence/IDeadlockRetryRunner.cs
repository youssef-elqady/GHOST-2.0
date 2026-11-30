namespace GHOST.Application.Abstractions.Persistence;

/// <summary>
/// Runs one whole handler operation, and runs it again from the start (new scope, new DbContext, new transaction, same
/// idempotency key) only when the database reports a deadlock (SQL 1205). Max 3 attempts. Nothing else is retried.
/// </summary>
public interface IDeadlockRetryRunner
{
    Task<TResult> RunAsync<THandler, TResult>(
        string operation,
        string? idempotencyKey,
        Func<THandler, CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken = default) where THandler : notnull;
}

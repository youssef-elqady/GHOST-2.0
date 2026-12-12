using GHOST.Application.Common.Exceptions;
using Microsoft.Data.SqlClient;

namespace GHOST.Infrastructure.Persistence;

public sealed record DeadlockRetryEvent(string Operation, int Attempt, int MaxAttempts, int ErrorNumber, int WaitMilliseconds);

/// <summary>
/// Bounded retry for SQL Server deadlock victims only (error 1205). The delegate is the WHOLE operation: it must build a new
/// DbContext, a new transaction and re-check the idempotency key every time it is called. Never use it around SaveChanges alone.
/// </summary>
public static class DeadlockRetry
{
    public const int DeadlockErrorNumber = 1205;
    public const int MaxAttempts = 3;

    /// <summary>First wait, before the second attempt. Owner, 12 Dec 2026: a short, graduated delay, never a longer timeout.</summary>
    public const int BaseDelayMilliseconds = 100;

    /// <summary>Each retry waits this many times the one before it: 100 ms, then 300 ms.</summary>
    public const int GrowthFactor = 3;

    /// <summary>Added on top of the graduated delay so two victims do not come back at the same instant.</summary>
    public const int JitterStepMilliseconds = 50;

    /// <summary>The wait before retry number <paramref name="attempt"/> (1 = before the second attempt), graduated, plus jitter.</summary>
    public static int DelayFor(int attempt, int jitter)
        => BaseDelayMilliseconds * (int)Math.Pow(GrowthFactor, Math.Max(0, attempt - 1)) + Math.Max(0, jitter);

    /// <summary>True only for 1205 (also when wrapped in DbUpdateException or InvalidOperationException) or our own lock-victim signal.</summary>
    public static bool IsDeadlock(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is RetryableDeadlockException)
                return true;
            if (current is SqlException sql && sql.Errors.Cast<SqlError>().Any(e => e.Number == DeadlockErrorNumber))
                return true;
        }
        return false;
    }

    public static async Task<T> ExecuteAsync<T>(
        string operation,
        Func<int, CancellationToken, Task<T>> attempt,
        Func<DeadlockRetryEvent, Task>? onRetry,
        CancellationToken cancellationToken,
        Func<int>? jitterMilliseconds = null)
    {
        jitterMilliseconds ??= () => Random.Shared.Next(0, JitterStepMilliseconds + 1);
        for (var number = 1; ; number++)
        {
            try
            {
                return await attempt(number, cancellationToken);
            }
            catch (Exception exception) when (IsDeadlock(exception))
            {
                if (number >= MaxAttempts)
                    throw new PersistenceConflictException(
                        "The system was busy and could not finish this operation. Nothing was saved twice. Try again with the same request.",
                        exception);

                var wait = DelayFor(number, jitterMilliseconds());
                if (onRetry is not null)
                    await onRetry(new DeadlockRetryEvent(operation, number, MaxAttempts, DeadlockErrorNumber, wait));
                await Task.Delay(wait, cancellationToken);
            }
        }
    }
}

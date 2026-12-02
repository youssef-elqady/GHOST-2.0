using System.Text.Json;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Production runner: every attempt gets its own DI scope, so its own DbContext, transaction and handler.
/// Every retry is logged and written to the audit log in its own scope and save, outside the rolled-back transaction.
/// </summary>
public sealed class DeadlockRetryRunner : IDeadlockRetryRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<DeadlockRetryRunner> _logger;

    public DeadlockRetryRunner(IServiceScopeFactory scopes, ILogger<DeadlockRetryRunner> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public Task<TResult> RunAsync<THandler, TResult>(
        string operation,
        string? idempotencyKey,
        Func<THandler, CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken = default) where THandler : notnull
        => DeadlockRetry.ExecuteAsync(
            operation,
            async (_, ct) =>
            {
                await using var scope = _scopes.CreateAsyncScope();
                return await work(scope.ServiceProvider.GetRequiredService<THandler>(), ct);
            },
            evt => RecordRetryAsync(evt, idempotencyKey),
            cancellationToken);

    private async Task RecordRetryAsync(DeadlockRetryEvent evt, string? idempotencyKey)
    {
        _logger.LogWarning(
            "Deadlock retry: operation {Operation}, attempt {Attempt} of {Max} failed with SQL {Error}, waiting {Wait} ms, key {Key}",
            evt.Operation, evt.Attempt, evt.MaxAttempts, evt.ErrorNumber, evt.WaitMilliseconds, idempotencyKey);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            db.AuditLogs.Add(AuditLog.Create(
                actorType: "System",
                userId: null,
                action: "Deadlock.Retried",
                entityType: evt.Operation,
                entityId: idempotencyKey is { Length: > 100 } ? idempotencyKey[..100] : idempotencyKey,
                newValues: JsonSerializer.Serialize(new { attempt = evt.Attempt, evt.MaxAttempts, error = evt.ErrorNumber, waitMs = evt.WaitMilliseconds })));
            await db.SaveChangesAsync();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not write the deadlock retry audit row for {Operation}", evt.Operation);
        }
    }
}

using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface IOutageRepository
{
    Task<DateTimeOffset?> GetHeartbeatAsync(CancellationToken cancellationToken = default);

    /// <summary>Persists the heartbeat immediately (its own save, no business change attached).</summary>
    Task SaveHeartbeatAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stages the heartbeat on the unit of work, so it is committed by the same SaveChanges as the sessions the
    /// recovery closes. Never a separate write: a stale beat after a successful close would make the next start
    /// treat a session started after the recovery as an outage casualty.
    /// </summary>
    void SetHeartbeat(DateTimeOffset now) { }

    Task<IReadOnlyList<Session>> ListActiveSessionsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Session>> ListNeedingReviewAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, string>> GetDeviceNamesAsync(
        IReadOnlyCollection<Guid> deviceIds, CancellationToken cancellationToken = default);

    /// <summary>The shift that is open right now, if any.</summary>
    Task<Guid?> GetOpenShiftIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);

    /// <summary>Frees the device a closed session was using.</summary>
    Task ReleaseDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Completed sessions closed by an outage whose notice the Admin has not acknowledged yet.</summary>
    Task<IReadOnlyList<Session>> ListUnacknowledgedAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Session>>([]);

    Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default) => Task.FromResult<Session?>(null);
}

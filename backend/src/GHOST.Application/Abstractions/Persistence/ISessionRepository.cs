using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface ISessionRepository
{
    Task<Session?> GetByIdAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default);

    Task<Session?> GetActiveByDeviceAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default);

    Task<Device?> GetDeviceForStartAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default);

    Task<Shift?> GetShiftAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default);

    Task AddAsync(
        Session session,
        CancellationToken cancellationToken = default);

    /// <summary>Active sessions that carry a chosen time limit. The close sweep reads these every few seconds.</summary>
    Task<IReadOnlyList<Session>> ListActiveTimedSessionsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Session>>([]);

    /// <summary>The shift that is open right now, if any. A session can only be closed into an open shift.</summary>
    Task<Guid?> GetOpenShiftIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);

    /// <summary>Frees the device a closed session was using.</summary>
    Task ReleaseDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

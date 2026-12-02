using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface IDeviceRepository
{
    Task<IReadOnlyList<Device>> GetAllAsync(
        CancellationToken cancellationToken = default);

    Task<Device?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task AddAsync(
        Device device,
        CancellationToken cancellationToken = default);

    /// <summary>True while a session on this device has not ended (running, paused or waiting to be completed).</summary>
    Task<bool> HasOpenSessionAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>True when any session segment (including a running one) has used this device.</summary>
    Task<bool> HasSessionHistoryAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default);

    void Remove(Device device);
}

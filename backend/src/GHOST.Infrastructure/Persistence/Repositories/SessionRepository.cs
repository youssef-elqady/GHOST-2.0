using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class SessionRepository : ISessionRepository
{
    private readonly GHOSTDbContext _dbContext;

    public SessionRepository(GHOSTDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Session?> GetByIdAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.Sessions
            .Include(session => session.Segments)
                .ThenInclude(segment => segment.Pauses)
            .FirstOrDefaultAsync(
                session => session.Id == sessionId,
                cancellationToken);
    }

    public Task<Session?> GetActiveByDeviceAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.Sessions
            .Where(session => session.Status == SessionStatus.Active)
            .Where(session => session.Segments.Any(
                segment => segment.DeviceId == deviceId && segment.EndedAt == null))
            .Include(session => session.Segments)
                .ThenInclude(segment => segment.Pauses)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<Device?> GetDeviceForStartAsync(
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.Devices
            .Include(device => device.Rates)
            .FirstOrDefaultAsync(
                device => device.Id == deviceId,
                cancellationToken);
    }

    public Task<Shift?> GetShiftAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.Shifts
            .FirstOrDefaultAsync(
                shift => shift.Id == shiftId,
                cancellationToken);
    }

    public async Task AddAsync(
        Session session,
        CancellationToken cancellationToken = default)
    {
        await _dbContext.Sessions.AddAsync(session, cancellationToken);
    }

    public async Task<IReadOnlyList<Session>> ListActiveTimedSessionsAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Sessions
            .Where(session => session.Status == SessionStatus.Active && session.TimeLimitMinutes != null)
            .Include(session => session.Segments)
                .ThenInclude(segment => segment.Pauses)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }

    public async Task<Guid?> GetOpenShiftIdAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Shifts.AsNoTracking()
            .Where(shift => shift.Status == ShiftStatus.Open)
            .Select(shift => (Guid?)shift.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task ReleaseDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var device = await _dbContext.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken);
        // Only a device that is actually in use is freed; one in maintenance or already free stays as it is.
        if (device is { IsActive: true } && device.Status is DeviceStatus.Running or DeviceStatus.Paused or DeviceStatus.Reserved)
            device.MarkAsAvailable();
    }
}

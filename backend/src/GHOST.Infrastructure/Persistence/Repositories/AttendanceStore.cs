using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class AttendanceStore : IAttendanceStore
{
    private readonly GHOSTDbContext _db;
    public AttendanceStore(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<WorkerDayRate>> DayRatesAsync(DateOnly upTo, CancellationToken cancellationToken = default)
        => await _db.WorkerDayRates.AsNoTracking().Where(r => r.EffectiveFrom <= upTo).OrderBy(r => r.EffectiveFrom).ToListAsync(cancellationToken);

    /// <summary>
    /// Read for a write (review P0-2): the handler corrects the rate and saves. With AsNoTracking the entity came back
    /// detached, EF issued no UPDATE, and the correction returned success while writing a "rate corrected" audit row for a
    /// rate that never changed.
    /// </summary>
    public Task<WorkerDayRate?> GetDayRateStartingAsync(Guid workerId, DateOnly from, CancellationToken cancellationToken = default)
        => _db.WorkerDayRates.FirstOrDefaultAsync(r => r.WorkerId == workerId && r.EffectiveFrom == from, cancellationToken);

    public async Task AddDayRateAsync(WorkerDayRate rate, CancellationToken cancellationToken = default)
        => await _db.WorkerDayRates.AddAsync(rate, cancellationToken);

    public async Task<IReadOnlyList<WorkerAttendance>> AttendanceAsync(DateOnly from, DateOnly toExclusive, CancellationToken cancellationToken = default)
        => await _db.WorkerAttendance.AsNoTracking().Where(a => a.Day >= from && a.Day < toExclusive).ToListAsync(cancellationToken);

    public Task<WorkerAttendance?> GetAttendanceAsync(Guid workerId, DateOnly day, CancellationToken cancellationToken = default)
        => _db.WorkerAttendance.FirstOrDefaultAsync(a => a.WorkerId == workerId && a.Day == day, cancellationToken);

    public Task<WorkerAttendance?> GetAttendanceForShiftAsync(Guid workerId, Guid shiftId, CancellationToken cancellationToken = default)
        => _db.WorkerAttendance.FirstOrDefaultAsync(a => a.WorkerId == workerId && a.ShiftId == shiftId, cancellationToken);

    public async Task AddAttendanceAsync(WorkerAttendance row, CancellationToken cancellationToken = default)
        => await _db.WorkerAttendance.AddAsync(row, cancellationToken);
}

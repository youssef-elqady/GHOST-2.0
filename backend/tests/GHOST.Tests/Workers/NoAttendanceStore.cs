using GHOST.Application.Workers;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Workers;

/// <summary>
/// An attendance store with nothing in it, for the worker tests that are about wages and withdrawals. Attendance is a
/// required dependency of WorkersHandler now (review P0-1), so a test that does not care about it still has to pass one.
/// </summary>
public sealed class NoAttendanceStore : IAttendanceStore
{
    public Task<IReadOnlyList<WorkerDayRate>> DayRatesAsync(DateOnly upTo, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WorkerDayRate>>(Array.Empty<WorkerDayRate>());
    public Task<WorkerDayRate?> GetDayRateStartingAsync(Guid workerId, DateOnly from, CancellationToken ct = default)
        => Task.FromResult<WorkerDayRate?>(null);
    public Task AddDayRateAsync(WorkerDayRate rate, CancellationToken ct = default) => Task.CompletedTask;
    public Task<IReadOnlyList<WorkerAttendance>> AttendanceAsync(DateOnly from, DateOnly toExclusive, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WorkerAttendance>>(Array.Empty<WorkerAttendance>());
    public Task<WorkerAttendance?> GetAttendanceAsync(Guid workerId, DateOnly day, CancellationToken ct = default)
        => Task.FromResult<WorkerAttendance?>(null);
    public Task<WorkerAttendance?> GetAttendanceForShiftAsync(Guid workerId, Guid shiftId, CancellationToken ct = default)
        => Task.FromResult<WorkerAttendance?>(null);
    public Task AddAttendanceAsync(WorkerAttendance row, CancellationToken ct = default) => Task.CompletedTask;
}

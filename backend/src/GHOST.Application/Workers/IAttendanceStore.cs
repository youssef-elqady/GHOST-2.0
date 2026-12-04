using GHOST.Domain.Entities;

namespace GHOST.Application.Workers;

/// <summary>
/// Reads and writes for the day-rate side of a worker: the rate history and the day-by-day attendance. Kept apart from
/// <see cref="IWorkerStore"/> so the withdrawal side and its fakes stay untouched.
/// </summary>
public interface IAttendanceStore
{
    /// <summary>Every rate row up to and including this day, so the rate in force on any day can be worked out.</summary>
    Task<IReadOnlyList<WorkerDayRate>> DayRatesAsync(DateOnly upTo, CancellationToken cancellationToken = default);
    Task<WorkerDayRate?> GetDayRateStartingAsync(Guid workerId, DateOnly from, CancellationToken cancellationToken = default);
    Task AddDayRateAsync(WorkerDayRate rate, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkerAttendance>> AttendanceAsync(DateOnly from, DateOnly toExclusive, CancellationToken cancellationToken = default);
    Task<WorkerAttendance?> GetAttendanceAsync(Guid workerId, DateOnly day, CancellationToken cancellationToken = default);
    /// <summary>The row this shift recorded for this worker, if it already recorded one.</summary>
    Task<WorkerAttendance?> GetAttendanceForShiftAsync(Guid workerId, Guid shiftId, CancellationToken cancellationToken = default);
    Task AddAttendanceAsync(WorkerAttendance row, CancellationToken cancellationToken = default);
}

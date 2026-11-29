
using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface IBusinessDayRepository
{
    Task<BusinessDay?> GetForShiftOpeningAsync(
        Guid businessDayId,
        CancellationToken cancellationToken = default);

    Task<BusinessDay?> GetByDateAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken = default);

    Task<BusinessDay?> GetOpenAsync(
        CancellationToken cancellationToken = default);

    /// <summary>The open business day with its shifts, tracked so it can be closed.</summary>
    Task<BusinessDay?> GetOpenWithShiftsAsync(
        CancellationToken cancellationToken = default) => GetOpenAsync(cancellationToken);

    Task AddAsync(
        BusinessDay businessDay,
        CancellationToken cancellationToken = default);
}
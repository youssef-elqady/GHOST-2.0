using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Workers;

/// <summary>
/// The shifts a balance test needs to see: normally none, or the one shift a person has open right now. Everything else
/// throws, so a test that starts depending on more of the repository fails loudly instead of getting a silent zero.
/// </summary>
internal sealed class FakeShiftRepository : IShiftRepository
{
    public List<Shift> Open { get; } = new();

    /// <summary>The shifts a test reads by id, open or closed (the reversal path). An unknown id answers null.</summary>
    public List<Shift> Stored { get; } = new();

    public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Shift>>(Open.ToList());

    public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Shift>>(Open.Where(s => s.StaffUserId == userId).ToList());

    public Task<Shift?> GetWithCashAsync(Guid shiftId, CancellationToken cancellationToken = default)
        => Task.FromResult<Shift?>(Stored.FirstOrDefault(s => s.Id == shiftId));

    public Task<Shift?> GetAsync(Guid shiftId, CancellationToken cancellationToken = default)
        => Task.FromResult<Shift?>(Stored.FirstOrDefault(s => s.Id == shiftId));
    public Task<bool> HandoverExistsAsync(Guid fromShiftId, Guid toShiftId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task AddHandoverAsync(ShiftHandover handover, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

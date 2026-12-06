using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface IShiftRepository
{
    /// <summary>Loads a shift together with its cash ledger entries.</summary>
    Task<Shift?> GetWithCashAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default);

    Task<Shift?> GetAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The cash physically in the drawer now: what the last closed shift counted, minus whatever the owner took out of that
    /// drawer after it closed. Null when no shift has ever closed (the first shift of the venue). The next shift must open
    /// with exactly this amount (owner's rule, 3 Dec 2026: a drawer that closed at 1,000 and then gave up 500 to the owner
    /// opens at 500, so the person opening is not charged with money that is no longer there).
    /// </summary>
    Task<decimal?> CashInDrawerNowAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<decimal?>(null);

    /// <summary>
    /// Every shift this user currently has open (with its cash ledger). Used to decide where a refund posts.
    /// Callers must treat more than one as an unexpected state and refuse, never pick one.
    /// </summary>
    Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every shift that is open right now, whoever owns it (with its cash ledger). The schema allows one, so more than one
    /// is an unexpected state: callers must refuse, never pick. Used to decide where a refund's cash leaves from.
    /// </summary>
    Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken cancellationToken = default);

    /// <summary>True when either shift already takes part in a recorded handover.</summary>
    Task<bool> HandoverExistsAsync(
        Guid fromShiftId,
        Guid toShiftId,
        CancellationToken cancellationToken = default);

    Task AddHandoverAsync(
        ShiftHandover handover,
        CancellationToken cancellationToken = default);
}

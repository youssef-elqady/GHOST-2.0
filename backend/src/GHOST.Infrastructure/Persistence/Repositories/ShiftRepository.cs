using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

/// <summary>
/// Shifts and the cash they hold. It is also where the treasury pool lock is hosted: the pool itself is computed from
/// shift rows (the open drawer, then the latest closed drawer), and every handler that moves money already holds a
/// shift repository, so hosting the lock here keeps it on the same database context as the writes it protects without
/// adding a dependency to any handler's constructor.
/// </summary>
public sealed class ShiftRepository : IShiftRepository, ITreasuryPoolGuardHost
{
    private readonly GHOSTDbContext _dbContext;
    private readonly SqlTreasuryPoolGuard _poolGuard;

    public ShiftRepository(GHOSTDbContext dbContext)
    {
        _dbContext = dbContext;
        _poolGuard = new SqlTreasuryPoolGuard(dbContext);
    }

    public Task<ITreasuryPoolLease> AcquireTreasuryPoolAsync(CancellationToken cancellationToken = default)
        => _poolGuard.AcquireTreasuryPoolAsync(cancellationToken);

    public Task<Shift?> GetWithCashAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.Shifts
            .Include(shift => shift.CashTransactions)
            .FirstOrDefaultAsync(shift => shift.Id == shiftId, cancellationToken);
    }

    public async Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Shifts
            .Include(shift => shift.CashTransactions)
            .Where(shift => shift.Status == GHOST.Domain.Enums.ShiftStatus.Open)
            .Take(2)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.Shifts
            .Include(shift => shift.CashTransactions)
            .Where(shift => shift.StaffUserId == userId && shift.Status == GHOST.Domain.Enums.ShiftStatus.Open)
            .Take(2)
            .ToListAsync(cancellationToken);
    }

    public async Task<decimal?> CashInDrawerNowAsync(CancellationToken cancellationToken = default)
    {
        var shift = await _dbContext.Shifts.AsNoTracking()
            .Where(s => s.Status == ShiftStatus.Closed && s.ActualCash != null)
            .OrderByDescending(s => s.ClosedAt)
            .Select(s => new { s.Id, ActualCash = s.ActualCash!.Value })
            .FirstOrDefaultAsync(cancellationToken);
        if (shift is null) return null;

        // Cash the owner took out of that drawer after the shift closed is no longer in it. Cash drawn while the shift was
        // still open already lowered what the shift was expected to hold, so it is not taken off the counted figure again.
        var takenAfterClose = await _dbContext.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(part => part.ShiftId == shift.Id && !part.ShiftWasOpen)
            .SumAsync(part => (decimal?)part.Amount, cancellationToken) ?? 0m;
        return shift.ActualCash - takenAfterClose;
    }

    public Task<Shift?> GetAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.Shifts.FirstOrDefaultAsync(shift => shift.Id == shiftId, cancellationToken);
    }

    public Task<bool> HandoverExistsAsync(
        Guid fromShiftId,
        Guid toShiftId,
        CancellationToken cancellationToken = default)
    {
        return _dbContext.ShiftHandovers.AnyAsync(
            handover => handover.FromShiftId == fromShiftId || handover.ToShiftId == toShiftId,
            cancellationToken);
    }

    public async Task AddHandoverAsync(
        ShiftHandover handover,
        CancellationToken cancellationToken = default)
    {
        await _dbContext.ShiftHandovers.AddAsync(handover, cancellationToken);
    }
}

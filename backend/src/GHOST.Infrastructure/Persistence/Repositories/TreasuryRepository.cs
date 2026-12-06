using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class TreasuryRepository : ITreasuryRepository
{
    private readonly GHOSTDbContext _db;

    public TreasuryRepository(GHOSTDbContext db) => _db = db;

    public async Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken cancellationToken = default)
    {
        var shift = await _db.Shifts.AsNoTracking()
            .Where(s => s.Status == ShiftStatus.Closed && s.ActualCash != null && s.ClosedAt != null)
            .OrderByDescending(s => s.ClosedAt)
            .Select(s => new { s.Id, ActualCash = s.ActualCash!.Value, ClosedAt = s.ClosedAt!.Value })
            .FirstOrDefaultAsync(cancellationToken);
        if (shift is null) return null;

        // Only what left the drawer after the shift closed: a draw made while it was still open already lowered its
        // expected cash, so counting it here too would take it off the pool twice.
        var collected = await _db.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shift.Id && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0m;
        return new ClosedShiftCashSnapshot(shift.Id, shift.ActualCash, shift.ClosedAt, collected);
    }

    public async Task AddDrawAsync(TreasuryDraw draw, CancellationToken cancellationToken = default)
        => await _db.Set<TreasuryDraw>().AddAsync(draw, cancellationToken);

    public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default)
        => _db.Set<TreasuryDraw>().Include(d => d.Parts).FirstOrDefaultAsync(d => d.IdempotencyKey == key, cancellationToken);

    public async Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken cancellationToken = default)
        => await _db.Set<TreasuryDraw>().AsNoTracking().Include(d => d.Parts)
            .OrderByDescending(d => d.CreatedAt).Take(200).ToListAsync(cancellationToken);
}

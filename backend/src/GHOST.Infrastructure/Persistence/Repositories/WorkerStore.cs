using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class WorkerStore : IWorkerStore
{
    private readonly GHOSTDbContext _db;
    public WorkerStore(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<Worker>> ListActiveAsync(CancellationToken cancellationToken = default)
        => await _db.Workers.AsNoTracking().Where(w => w.IsActive).OrderBy(w => w.Name).ToListAsync(cancellationToken);

    public Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken = default)
        => _db.Set<GHOST.Infrastructure.Identity.ApplicationUser>().AsNoTracking().AnyAsync(u => u.Id == userId, cancellationToken);

    public Task<bool> UserAlreadyLinkedAsync(Guid userId, CancellationToken cancellationToken = default)
        => _db.Workers.AsNoTracking().AnyAsync(w => w.LinkedUserId == userId, cancellationToken);

    public async Task<IReadOnlyList<WorkerWithdrawalRowDto>> ListForWorkerAsync(Guid workerId, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken = default)
    {
        var rows = await _db.WorkerWithdrawals.AsNoTracking()
            .Where(w => w.WorkerId == workerId && w.CreatedAt >= fromInclusive && w.CreatedAt < toExclusive)
            .OrderByDescending(w => w.CreatedAt).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.CreatedById).Distinct().ToList();
        var names = await _db.Set<GHOST.Infrastructure.Identity.ApplicationUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        var reversedIds = (await _db.WorkerWithdrawals.AsNoTracking().Where(w => w.WorkerId == workerId && w.ReversalOfId != null).Select(w => w.ReversalOfId!.Value).ToListAsync(cancellationToken)).ToHashSet();
        return rows.Select(r => new WorkerWithdrawalRowDto(r.Id, r.Amount, r.Note, r.Reason, r.CreatedAt, names.GetValueOrDefault(r.CreatedById), r.ReversalOfId != null, reversedIds.Contains(r.Id))).ToList();
    }

    public Task<Worker?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.Workers.FirstOrDefaultAsync(w => w.Id == id, cancellationToken);

    public Task<Worker?> FindByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
        => _db.Workers.AsNoTracking().FirstOrDefaultAsync(w => w.NormalizedName == normalizedName, cancellationToken);

    public async Task AddAsync(Worker worker, CancellationToken cancellationToken = default)
        => await _db.Workers.AddAsync(worker, cancellationToken);

    public Task<WorkerWithdrawal?> GetWithdrawalByKeyAsync(Guid userId, string key, CancellationToken cancellationToken = default)
        => _db.WorkerWithdrawals.AsNoTracking().FirstOrDefaultAsync(w => w.CreatedById == userId && w.IdempotencyKey == key, cancellationToken);

    public Task<WorkerWithdrawal?> GetWithdrawalAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.WorkerWithdrawals.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id, cancellationToken);

    public Task<bool> IsReversedAsync(Guid withdrawalId, CancellationToken cancellationToken = default)
        => _db.WorkerWithdrawals.AsNoTracking().AnyAsync(w => w.ReversalOfId == withdrawalId, cancellationToken);

    public async Task AddWithdrawalAsync(WorkerWithdrawal withdrawal, CancellationToken cancellationToken = default)
        => await _db.WorkerWithdrawals.AddAsync(withdrawal, cancellationToken);

    public async Task<IReadOnlyList<MyWorkerWithdrawalDto>> ListForShiftByUserAsync(Guid shiftId, Guid userId, CancellationToken cancellationToken = default)
        => await (from w in _db.WorkerWithdrawals.AsNoTracking()
                  join k in _db.Workers.AsNoTracking() on w.WorkerId equals k.Id
                  where w.ShiftId == shiftId && w.CreatedById == userId && w.ReversalOfId == null
                        && !_db.WorkerWithdrawals.Any(r => r.ReversalOfId == w.Id)
                  orderby w.CreatedAt descending
                  select new MyWorkerWithdrawalDto(w.Id, k.Name, w.Amount, w.Note, w.CreatedAt)).ToListAsync(cancellationToken);

    public Task<WorkerWage?> GetWageInForceAsync(Guid workerId, DateOnly onDay, CancellationToken cancellationToken = default)
        => _db.WorkerWages.AsNoTracking().Where(w => w.WorkerId == workerId && w.EffectiveFrom <= onDay)
            .OrderByDescending(w => w.EffectiveFrom).FirstOrDefaultAsync(cancellationToken);

    public Task<WorkerWage?> GetWageStartingAsync(Guid workerId, DateOnly from, CancellationToken cancellationToken = default)
        => _db.WorkerWages.AsNoTracking().FirstOrDefaultAsync(w => w.WorkerId == workerId && w.EffectiveFrom == from, cancellationToken);

    public async Task AddWageAsync(WorkerWage wage, CancellationToken cancellationToken = default)
        => await _db.WorkerWages.AddAsync(wage, cancellationToken);

    public Task<WorkerMonthDays?> GetDaysAsync(Guid workerId, DateOnly month, CancellationToken cancellationToken = default)
        => _db.WorkerMonthDays.FirstOrDefaultAsync(d => d.WorkerId == workerId && d.Month == month, cancellationToken);

    public async Task AddDaysAsync(WorkerMonthDays days, CancellationToken cancellationToken = default)
        => await _db.WorkerMonthDays.AddAsync(days, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, decimal>> WithdrawnByWorkerAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken = default)
        => (await _db.WorkerWithdrawals.AsNoTracking().Where(w => w.CreatedAt >= fromInclusive && w.CreatedAt < toExclusive)
            .GroupBy(w => w.WorkerId).Select(g => new { g.Key, Sum = g.Sum(x => x.ReversalOfId == null ? x.Amount : -x.Amount) }).ToListAsync(cancellationToken))
            .ToDictionary(x => x.Key, x => x.Sum);

    public async Task<IReadOnlyDictionary<Guid, decimal>> DaysByWorkerAsync(DateOnly month, CancellationToken cancellationToken = default)
        => await _db.WorkerMonthDays.AsNoTracking().Where(d => d.Month == month).ToDictionaryAsync(d => d.WorkerId, d => d.DaysWorked, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, decimal>> ShiftMinutesByUserAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // A shift belongs to the month it was opened in. An open shift counts up to now.
        var rows = await _db.Shifts.AsNoTracking().Where(s => s.OpenedAt >= fromInclusive && s.OpenedAt < toExclusive)
            .Select(s => new { s.StaffUserId, s.OpenedAt, s.ClosedAt }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.StaffUserId).ToDictionary(g => g.Key,
            g => g.Sum(r => Math.Max(0m, (decimal)((r.ClosedAt ?? now) - r.OpenedAt).TotalMinutes)));
    }
}

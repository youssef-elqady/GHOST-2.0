using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class ManualDebtRepository : IManualDebtStore
{
    private readonly GHOSTDbContext _db;

    public ManualDebtRepository(GHOSTDbContext db) => _db = db;

    public Task<ManualDebt?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.Set<ManualDebt>().Include(d => d.Settlements).FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ManualDebt>> ListAsync(bool includeHidden, CancellationToken cancellationToken = default)
        => await _db.Set<ManualDebt>().AsNoTracking()
            .Where(d => includeHidden || d.Status != ManualDebtStatus.Hidden)
            .OrderByDescending(d => d.CreatedAt).Take(500).ToListAsync(cancellationToken);

    public async Task AddAsync(ManualDebt debt, CancellationToken cancellationToken = default)
        => await _db.Set<ManualDebt>().AddAsync(debt, cancellationToken);

    public Task<ManualDebt?> FindByKeyAsync(string key, CancellationToken cancellationToken = default)
        => _db.Set<ManualDebt>().FirstOrDefaultAsync(d => d.IdempotencyKey == key, cancellationToken);

    public Task<ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken cancellationToken = default)
        => _db.Set<ManualDebtSettlement>().FirstOrDefaultAsync(s => s.IdempotencyKey == key, cancellationToken);
}

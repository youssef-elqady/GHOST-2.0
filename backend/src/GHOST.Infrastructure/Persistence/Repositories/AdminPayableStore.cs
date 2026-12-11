using GHOST.Application.Payables;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class AdminPayableStore : IAdminPayableStore
{
    private readonly GHOSTDbContext _db;

    public AdminPayableStore(GHOSTDbContext db) => _db = db;

    public async Task AddAsync(AdminPayable payable, CancellationToken cancellationToken = default)
        => await _db.AdminPayables.AddAsync(payable, cancellationToken);

    public Task<AdminPayable?> GetAsync(Guid payableId, CancellationToken cancellationToken = default)
        => _db.AdminPayables.Include(p => p.Settlements).FirstOrDefaultAsync(p => p.Id == payableId, cancellationToken);

    public Task<AdminPayable?> ForExpenseAsync(Guid expenseEntryId, CancellationToken cancellationToken = default)
        => _db.AdminPayables.Include(p => p.Settlements)
            .FirstOrDefaultAsync(p => p.ExpenseEntryId == expenseEntryId, cancellationToken);

    public Task<AdminPayableSettlement?> SettlementByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
        => _db.Set<AdminPayableSettlement>().AsNoTracking()
            .FirstOrDefaultAsync(s => s.IdempotencyKey == idempotencyKey, cancellationToken);

    public Task<bool> ExpenseReversedAsync(Guid expenseEntryId, CancellationToken cancellationToken = default)
        => _db.ExpenseEntries.AsNoTracking()
            .AnyAsync(e => e.ReversalOfId == expenseEntryId, cancellationToken);
}

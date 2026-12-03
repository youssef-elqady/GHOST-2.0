using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

public sealed class WithdrawalCategoryStore : IWithdrawalCategoryStore
{
    private readonly GHOSTDbContext _db;

    public WithdrawalCategoryStore(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<WithdrawalCategoryDefinition>> ListAsync(
        bool includeInactive,
        CancellationToken cancellationToken = default)
    {
        var query = _db.WithdrawalCategories.AsNoTracking();
        if (!includeInactive)
            query = query.Where(x => x.IsActive);

        return await query.OrderBy(x => x.Name).ToListAsync(cancellationToken);
    }

    public Task<WithdrawalCategoryDefinition?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.WithdrawalCategories.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<bool> IsActiveAsync(string name, CancellationToken cancellationToken = default)
    {
        var trimmed = (name ?? string.Empty).Trim().ToUpperInvariant();
        return _db.WithdrawalCategories.AsNoTracking()
            .AnyAsync(x => x.IsActive && x.Name.ToUpper() == trimmed, cancellationToken);
    }

    public void Add(WithdrawalCategoryDefinition definition) => _db.WithdrawalCategories.Add(definition);
}

using GHOST.Application.Customers;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class CustomerStore : ICustomerStore
{
    private readonly GHOSTDbContext _db;
    public CustomerStore(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<Customer>> ListAsync(string? search, int take, bool includeInactive, CancellationToken cancellationToken = default)
    {
        var q = _db.Customers.AsNoTracking().Where(c => includeInactive || c.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var folded = NameNormalizer.Fold(search);
            q = q.Where(c => c.NormalizedName.Contains(folded));
        }
        return await q.OrderBy(c => c.Name).Take(take).ToListAsync(cancellationToken);
    }

    public Task<Customer?> FindByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
        => _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.NormalizedName == normalizedName, cancellationToken);

    public Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => _db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task AddAsync(Customer customer, CancellationToken cancellationToken = default)
        => await _db.Customers.AddAsync(customer, cancellationToken);
}

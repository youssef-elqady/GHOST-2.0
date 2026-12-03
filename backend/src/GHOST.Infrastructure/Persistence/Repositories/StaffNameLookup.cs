using GHOST.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class StaffNameLookup : IStaffNameLookup
{
    private readonly GHOSTDbContext _db;

    public StaffNameLookup(GHOSTDbContext db) => _db = db;

    public async Task<string?> GetNameAsync(Guid userId, CancellationToken cancellationToken = default)
        => await _db.Users.Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
}

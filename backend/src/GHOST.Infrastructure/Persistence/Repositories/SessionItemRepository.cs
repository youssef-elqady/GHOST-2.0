using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class SessionItemRepository : ISessionItemRepository
{
    private readonly GHOSTDbContext _db;
    public SessionItemRepository(GHOSTDbContext db) { _db = db; }

    public async Task AddAsync(SessionItem item, CancellationToken cancellationToken = default)
        => await _db.SessionItems.AddAsync(item, cancellationToken);

    public Task<SessionItem?> GetAsync(Guid itemId, CancellationToken cancellationToken = default)
        => _db.SessionItems.FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken);

    public async Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => await _db.SessionItems.Where(i => i.SessionId == sessionId && i.RemovedAt == null).OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken);
}

using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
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

    // The drinks a cancelled session kept. A cancelled session is never invoiced (Session.GetTotalAmount returns 0 and
    // checkout refuses it), so an item that is still on it has never been charged and never moved stock.
    public async Task<IReadOnlyList<SessionItem>> ListUnchargedFromCancelledAsync(CancellationToken cancellationToken = default)
        => await _db.SessionItems.AsNoTracking()
            .Where(i => i.RemovedAt == null
                        && _db.Sessions.Any(s => s.Id == i.SessionId && s.Status == SessionStatus.Cancelled))
            .OrderBy(i => i.CreatedAt)
            .ToListAsync(cancellationToken);

    // Tracked on purpose: the checkout marks these items settled in the same transaction as the sale.
    public async Task<IReadOnlyList<SessionItem>> GetManyAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
        => itemIds.Count == 0
            ? Array.Empty<SessionItem>()
            : await _db.SessionItems.Where(i => itemIds.Contains(i.Id)).ToListAsync(cancellationToken);
}

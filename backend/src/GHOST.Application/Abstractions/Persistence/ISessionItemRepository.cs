using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface ISessionItemRepository
{
    Task AddAsync(SessionItem item, CancellationToken cancellationToken = default);

    Task<SessionItem?> GetAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>Items still on the session (not removed), oldest first.</summary>
    Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Drinks a cancelled session kept (owner, 6 Dec 2026): items still on a session that was cancelled, never charged.
    /// They are what the till shows on its drinks-only page, so a cancellation no longer throws the drinks away.
    /// </summary>
    Task<IReadOnlyList<SessionItem>> ListUnchargedFromCancelledAsync(CancellationToken cancellationToken = default);

    /// <summary>The items with these ids, tracked, so a checkout can settle them in its own transaction.</summary>
    Task<IReadOnlyList<SessionItem>> GetManyAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

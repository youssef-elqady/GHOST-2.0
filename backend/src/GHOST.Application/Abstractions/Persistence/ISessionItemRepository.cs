using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

public interface ISessionItemRepository
{
    Task AddAsync(SessionItem item, CancellationToken cancellationToken = default);

    Task<SessionItem?> GetAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>Items still on the session (not removed), oldest first.</summary>
    Task<IReadOnlyList<SessionItem>> ListActiveAsync(Guid sessionId, CancellationToken cancellationToken = default);
}

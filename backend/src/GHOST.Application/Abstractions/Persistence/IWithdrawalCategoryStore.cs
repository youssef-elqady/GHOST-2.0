using GHOST.Domain.Entities;

namespace GHOST.Application.Abstractions.Persistence;

/// <summary>Reads and adds the admin-defined withdrawal labels. A label is disabled, never deleted.</summary>
public interface IWithdrawalCategoryStore
{
    Task<IReadOnlyList<WithdrawalCategoryDefinition>> ListAsync(bool includeInactive, CancellationToken cancellationToken = default);

    Task<WithdrawalCategoryDefinition?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>True when an active label has this name, compared ignoring case and surrounding spaces.</summary>
    Task<bool> IsActiveAsync(string name, CancellationToken cancellationToken = default);

    void Add(WithdrawalCategoryDefinition definition);
}

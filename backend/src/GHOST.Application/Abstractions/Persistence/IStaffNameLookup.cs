namespace GHOST.Application.Abstractions.Persistence;

/// <summary>Resolves a staff user's display name (for ledger text such as a shift-deficit debt).</summary>
public interface IStaffNameLookup
{
    Task<string?> GetNameAsync(Guid userId, CancellationToken cancellationToken = default);
}

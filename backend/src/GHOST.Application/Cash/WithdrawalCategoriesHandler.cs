using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;

namespace GHOST.Application.Cash;

/// <summary>One admin-defined withdrawal label.</summary>
public sealed record WithdrawalCategoryDto(Guid Id, string Name, bool IsActive);

/// <summary>
/// The admin owns the list of withdrawal labels: add one, rename one, or stop offering it. Stopping never deletes a
/// label, because withdrawals already recorded under it must keep their name in the monthly totals.
/// </summary>
public sealed class WithdrawalCategoriesHandler
{
    private readonly IWithdrawalCategoryStore _store;
    private readonly IUnitOfWork _unitOfWork;

    public WithdrawalCategoriesHandler(IWithdrawalCategoryStore store, IUnitOfWork unitOfWork)
    {
        _store = store;
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<WithdrawalCategoryDto>> ListAsync(
        bool includeInactive,
        CancellationToken cancellationToken = default)
    {
        var rows = await _store.ListAsync(includeInactive, cancellationToken);
        return rows.Select(ToDto).ToList();
    }

    public async Task<Result<WithdrawalCategoryDto>> CreateAsync(
        string? name,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return Result<WithdrawalCategoryDto>.Failure("A category name is required.");

        var existing = await _store.ListAsync(includeInactive: true, cancellationToken);
        if (existing.Any(x => string.Equals(x.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            return Result<WithdrawalCategoryDto>.Failure("That category already exists.");

        var definition = WithdrawalCategoryDefinition.Create(trimmed, actorUserId);
        _store.Add(definition);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<WithdrawalCategoryDto>.Success(ToDto(definition));
    }

    public async Task<Result<WithdrawalCategoryDto>> RenameAsync(
        Guid id,
        string? name,
        CancellationToken cancellationToken = default)
    {
        var definition = await _store.GetAsync(id, cancellationToken);
        if (definition is null)
            return Result<WithdrawalCategoryDto>.Failure("Category was not found.");

        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return Result<WithdrawalCategoryDto>.Failure("A category name is required.");

        var existing = await _store.ListAsync(includeInactive: true, cancellationToken);
        if (existing.Any(x => x.Id != id && string.Equals(x.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            return Result<WithdrawalCategoryDto>.Failure("That category already exists.");

        definition.Rename(trimmed);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<WithdrawalCategoryDto>.Success(ToDto(definition));
    }

    public async Task<Result<WithdrawalCategoryDto>> SetActiveAsync(
        Guid id,
        bool active,
        CancellationToken cancellationToken = default)
    {
        var definition = await _store.GetAsync(id, cancellationToken);
        if (definition is null)
            return Result<WithdrawalCategoryDto>.Failure("Category was not found.");

        definition.SetActive(active);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<WithdrawalCategoryDto>.Success(ToDto(definition));
    }

    private static WithdrawalCategoryDto ToDto(WithdrawalCategoryDefinition definition)
        => new(definition.Id, definition.Name, definition.IsActive);
}

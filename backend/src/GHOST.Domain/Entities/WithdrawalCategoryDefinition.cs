using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// A label the admin defines for money taken out of the drawer (كهربا، إيجار، مشتريات للمكان...). Staff pick one when
/// they take cash out, and the monthly report totals what was taken under each label. A label is disabled, never
/// deleted, so a withdrawal recorded under it keeps a readable name.
/// </summary>
public sealed class WithdrawalCategoryDefinition
{
    public const int MaxNameLength = 50;

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string Name { get; private set; } = string.Empty;

    public bool IsActive { get; private set; } = true;

    public Guid CreatedById { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;

    private WithdrawalCategoryDefinition()
    {
    }

    public static WithdrawalCategoryDefinition Create(string? name, Guid createdById)
    {
        var definition = new WithdrawalCategoryDefinition { CreatedById = createdById };
        definition.Rename(name);
        return definition;
    }

    public void Rename(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
            throw new BusinessRuleValidationException("Withdrawal category name is required.");

        if (trimmed.Length > MaxNameLength)
            throw new BusinessRuleValidationException(
                $"Withdrawal category name cannot exceed {MaxNameLength} characters.");

        Name = trimmed;
    }

    public void SetActive(bool active) => IsActive = active;
}

using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>A cleaner or other worker who takes cash from the drawer. Not a system user: no login.</summary>
public sealed class Worker : BaseEntity
{
    public const int MaxNameLength = 100;

    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public Guid? CreatedById { get; private set; }

    /// <summary>The staff account of this person when they are a cashier. Null for helpers and other people without a login.</summary>
    public Guid? LinkedUserId { get; private set; }

    private Worker()
    {
    }

    public static Worker Create(string? name, Guid? createdById, Guid? linkedUserId = null)
    {
        var display = NameNormalizer.Display(name);
        if (display.Length == 0)
            throw new BusinessRuleValidationException("The worker name is required.");
        if (display.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The worker name cannot exceed {MaxNameLength} characters.");
        var folded = NameNormalizer.Fold(display);
        if (folded.Length == 0)
            throw new BusinessRuleValidationException("The worker name is required.");
        if (folded.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The worker name cannot exceed {MaxNameLength} characters.");
        return new Worker { Name = display, NormalizedName = folded, CreatedById = createdById, LinkedUserId = linkedUserId };
    }
}

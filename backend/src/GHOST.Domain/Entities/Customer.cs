using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>A person who buys on credit or gets a special price. One row per person; debts and payments add up on it.</summary>
public sealed class Customer : BaseEntity
{
    public const int MaxNameLength = 100;
    public const int MaxPhoneLength = 30;

    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public string? Phone { get; private set; }
    public bool IsActive { get; private set; } = true;
    public Guid? CreatedById { get; private set; }

    private Customer()
    {
    }

    public static Customer Create(string? name, string? phone, Guid? createdById)
    {
        var display = NameNormalizer.Display(name);
        if (display.Length == 0)
            throw new BusinessRuleValidationException("The customer name is required.");
        if (display.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The customer name cannot exceed {MaxNameLength} characters.");
        var folded = NameNormalizer.Fold(display);
        if (folded.Length == 0)
            throw new BusinessRuleValidationException("The customer name is required.");
        if (folded.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The customer name cannot exceed {MaxNameLength} characters.");
        var tel = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        if (tel is { Length: > MaxPhoneLength })
            throw new BusinessRuleValidationException($"The phone cannot exceed {MaxPhoneLength} characters.");
        return new Customer { Name = display, NormalizedName = folded, Phone = tel, CreatedById = createdById };
    }

    /// <summary>Edit the name or phone. The history (debts, payments, special prices) stays attached.</summary>
    public void Update(string? name, string? phone)
    {
        var display = NameNormalizer.Display(name);
        if (display.Length == 0)
            throw new BusinessRuleValidationException("The customer name is required.");
        if (display.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The customer name cannot exceed {MaxNameLength} characters.");
        var tel = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        if (tel is { Length: > MaxPhoneLength })
            throw new BusinessRuleValidationException($"The phone cannot exceed {MaxPhoneLength} characters.");
        Name = display;
        NormalizedName = NameNormalizer.Fold(display);
        Phone = tel;
        MarkAsUpdated();
    }

    /// <summary>Hides the person from pickers. Nothing is deleted: debts and payments stay.</summary>
    public void Deactivate()
    {
        if (!IsActive) return;
        IsActive = false;
        MarkAsUpdated();
    }

    public void Reactivate()
    {
        if (IsActive) return;
        IsActive = true;
        MarkAsUpdated();
    }
}

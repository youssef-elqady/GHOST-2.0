using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>A POS tile. Products point to it by the category text they carry. The ten built-in tiles have a key and are never deleted.</summary>
public sealed class ProductCategory : BaseEntity
{
    public const int MaxNameLength = 100;
    public const int MaxPrepStepsLength = 4000;
    public static readonly string[] AllowedIcons =
    [
        "citrus", "blend", "martini", "ice-cream", "snowflake", "coffee", "cup-soda", "cake", "cookie", "plus",
        "package", "wine", "beer", "candy", "milk", "sandwich", "soup", "leaf", "pizza", "sparkles", "droplet", "flame", "cherry", "apple", "popcorn"
    ];

    public string Name { get; private set; } = string.Empty;
    public string NormalizedName { get; private set; } = string.Empty;
    public string IconKey { get; private set; } = "package";
    public int SortOrder { get; private set; }
    public bool IsHidden { get; private set; }
    /// <summary>Set only on the ten built-in tiles (fresh, smoothie...). Lets old products with the old category names still land on the right tile.</summary>
    public string? BuiltInKey { get; private set; }
    /// <summary>How the drinks of this tile are made (steps, in the owner's words). Written by the Admin; read by Staff on the product card. Never money.</summary>
    public string? PrepSteps { get; private set; }

    private ProductCategory()
    {
    }

    public static ProductCategory Create(string? name, string? iconKey, int sortOrder, string? builtInKey = null)
    {
        var category = new ProductCategory { SortOrder = sortOrder, BuiltInKey = builtInKey };
        category.Rename(name);
        category.SetIcon(iconKey);
        return category;
    }

    public void Rename(string? name)
    {
        var display = NameNormalizer.Display(name);
        if (display.Length == 0)
            throw new BusinessRuleValidationException("The category name is required.");
        if (display.Length > MaxNameLength)
            throw new BusinessRuleValidationException($"The category name cannot exceed {MaxNameLength} characters.");
        Name = display;
        NormalizedName = NameNormalizer.Fold(display);
        MarkAsUpdated();
    }

    public void SetIcon(string? iconKey)
    {
        var key = string.IsNullOrWhiteSpace(iconKey) ? "package" : iconKey.Trim();
        if (!AllowedIcons.Contains(key))
            throw new BusinessRuleValidationException("The icon is not one of the allowed icons.");
        IconKey = key;
        MarkAsUpdated();
    }

    public void SetHidden(bool hidden)
    {
        IsHidden = hidden;
        MarkAsUpdated();
    }

    /// <summary>The method the barista follows for this family of drinks. Free text; an empty value clears it.</summary>
    public void SetPrepSteps(string? steps)
    {
        // One step per line, each trimmed, empty lines dropped: the card renders the lines as written.
        var text = string.IsNullOrWhiteSpace(steps)
            ? null
            : string.Join("\n", steps.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        if (text is { Length: > MaxPrepStepsLength })
            throw new BusinessRuleValidationException($"The preparation steps cannot exceed {MaxPrepStepsLength} characters.");
        PrepSteps = text;
        MarkAsUpdated();
    }

    public void SetSortOrder(int sortOrder)
    {
        SortOrder = sortOrder;
        MarkAsUpdated();
    }
}

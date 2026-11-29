namespace GHOST.Application.Suppliers;

/// <summary>
/// Supplier names are typed by staff as free text (there is no supplier table yet), so the same supplier can arrive
/// as "مصطفى حسنين", " مصطفى  حسنين " or "مصطفى حسنين". Everything the supplier pages group or match on goes through
/// these rules: trim, collapse runs of whitespace to one space, compare without case.
/// </summary>
public static class SupplierNames
{
    /// <summary>The name as it should be displayed, or null when nothing was typed.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    /// <summary>Stable grouping key. Empty string means "no supplier was recorded".</summary>
    public static string Key(string? raw) => (Normalize(raw) ?? string.Empty).ToLowerInvariant();

    /// <summary>True when both names belong to the same supplier (including both being empty).</summary>
    public static bool Same(string? left, string? right) => Key(left) == Key(right);
}

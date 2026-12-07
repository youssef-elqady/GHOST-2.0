using System.Text.Json;

namespace GHOST.LoadTests;

public sealed record ProductRow(
    Guid Id,
    string Name,
    string Category,
    string Status,
    bool TrackStock,
    bool IsIngredient,
    decimal StockQuantity,
    decimal SalePrice,
    string RecipeStatus)
{
    public bool IsSellable => string.Equals(Status, "Active", StringComparison.OrdinalIgnoreCase);
}

public sealed record RecipeLineRow(Guid IngredientId, string IngredientName, decimal Quantity);

public sealed record DeviceRow(Guid Id, string Name, bool IsActive);

public sealed record ApiResult(int Status, string Body, string? Error, long SizeBytes, TimeSpan Elapsed, string Path)
{
    public bool IsSuccess => Status is >= 200 and < 300;

    public JsonElement? Json
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Body)) return null;
            try { return JsonDocument.Parse(Body).RootElement.Clone(); }
            catch (JsonException) { return null; }
        }
    }

    public string? String(string property)
    {
        var json = Json;
        if (json is not { } element || element.ValueKind != JsonValueKind.Object) return null;
        foreach (var item in element.EnumerateObject())
            if (string.Equals(item.Name, property, StringComparison.OrdinalIgnoreCase))
                return item.Value.ValueKind switch
                {
                    JsonValueKind.String => item.Value.GetString(),
                    JsonValueKind.Number => item.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => null
                };
        return null;
    }

    public Guid? Guid(string property) =>
        System.Guid.TryParse(String(property), out var value) ? value : null;

    public decimal? Decimal(string property) =>
        decimal.TryParse(String(property), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    public string Describe() => $"{Status} {Path} {(Error is null ? string.Empty : "- " + Error)}";
}

public sealed record Finding(string Code, string Title, bool Passed, string Detail, string Severity = "defect");

public sealed class LoadEnvironment
{
    public required Guid BusinessDayId { get; init; }
    public required Guid ShiftId { get; init; }
    public required Guid AdminUserId { get; init; }
    public required TokenProvider Admin { get; init; }
    public required TokenProvider Staff { get; init; }
    public required IReadOnlyList<DeviceRow> Devices { get; init; }
    public required IReadOnlyList<ProductRow> LoadProducts { get; init; }
    public required IReadOnlyDictionary<Guid, ProductRow> Catalog { get; init; }
    public required IReadOnlyDictionary<Guid, IReadOnlyList<RecipeLineRow>> Recipes { get; init; }
    public required Guid? LastUnitProductId { get; init; }
    public required Dictionary<Guid, decimal> OpeningBalances { get; init; }
    public required DateTimeOffset StockAuditFrom { get; init; }
    public required List<string> Notes { get; init; }
}

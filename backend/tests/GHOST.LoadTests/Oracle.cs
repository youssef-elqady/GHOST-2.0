namespace GHOST.LoadTests;

/// <summary>
/// The independent oracle: it reads only what the API reports about the catalogue (prices and recipe lines) and applies
/// the venue's own rules itself. It never calls the sale handler, so a bug in the sale path cannot make the check agree
/// with it.
/// </summary>
public static class Oracle
{
    /// <summary>Recipe expanded to raw materials: quantity x line quantity, rounded once at the end (3 dp), like a sale.</summary>
    public static Dictionary<Guid, decimal> Expand(
        Guid productId,
        decimal quantity,
        IReadOnlyDictionary<Guid, ProductRow> catalog,
        IReadOnlyDictionary<Guid, IReadOnlyList<RecipeLineRow>> recipes)
    {
        var leaves = new Dictionary<Guid, decimal>();
        Walk(productId, quantity, catalog, recipes, leaves, new List<Guid>());
        leaves.Remove(productId);
        return leaves
            .Where(pair => pair.Value != 0m)
            .ToDictionary(pair => pair.Key, pair => decimal.Round(pair.Value, 3, MidpointRounding.AwayFromZero));
    }

    private static void Walk(
        Guid productId,
        decimal quantity,
        IReadOnlyDictionary<Guid, ProductRow> catalog,
        IReadOnlyDictionary<Guid, IReadOnlyList<RecipeLineRow>> recipes,
        Dictionary<Guid, decimal> leaves,
        List<Guid> stack)
    {
        if (!recipes.TryGetValue(productId, out var lines) || lines.Count == 0)
        {
            leaves[productId] = leaves.TryGetValue(productId, out var existing) ? existing + quantity : quantity;
            return;
        }

        if (stack.Contains(productId))
            throw new InvalidOperationException($"recipe cycle at {catalog.GetValueOrDefault(productId)?.Name ?? productId.ToString()}");
        if (stack.Count >= 4)
            throw new InvalidOperationException($"recipe deeper than 4 at {catalog.GetValueOrDefault(productId)?.Name ?? productId.ToString()}");

        stack.Add(productId);
        foreach (var line in lines)
            Walk(line.IngredientId, line.Quantity * quantity, catalog, recipes, leaves, stack);
        stack.RemoveAt(stack.Count - 1);
    }

    /// <summary>One invoice line: quantity x shelf price, rounded to 2 dp away from zero.</summary>
    public static decimal LineTotal(decimal price, decimal quantity) =>
        decimal.Round(price * quantity, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// What the stock of every raw material should change by for one sale of this product and quantity. A product with no
    /// recipe deducts its own row when it is tracked; an untracked product deducts nothing.
    /// </summary>
    public static Dictionary<Guid, decimal> ExpectedDeduction(
        ProductRow product,
        decimal quantity,
        IReadOnlyDictionary<Guid, ProductRow> catalog,
        IReadOnlyDictionary<Guid, IReadOnlyList<RecipeLineRow>> recipes)
    {
        var hasRecipe = recipes.TryGetValue(product.Id, out var lines) && lines.Count > 0;
        if (!hasRecipe)
            return product.TrackStock
                ? new Dictionary<Guid, decimal> { [product.Id] = quantity }
                : new Dictionary<Guid, decimal>();

        return Expand(product.Id, quantity, catalog, recipes);
    }
}

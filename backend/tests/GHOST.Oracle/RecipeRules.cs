namespace GHOST.Oracle;

/// <summary>One ingredient line of a recipe: how much of that ingredient goes into one serving.</summary>
public readonly record struct RecipeLineRule(Guid IngredientId, decimal QuantityPerServing);

/// <summary>
/// Recipe rules (owner, 2-6 Dec 2026): a drink built from a recipe takes its ingredients out of stock, per serving,
/// at each ingredient's current average cost; a made drink has no stock row of its own; an ingredient may go below
/// zero ("sell and flag") so the admin sees what to restock.
/// </summary>
public static class RecipeRules
{
    /// <summary>How much of each ingredient a number of servings uses.</summary>
    public static IReadOnlyDictionary<Guid, decimal> Usage(IEnumerable<RecipeLineRule> lines, decimal servings)
    {
        if (servings <= 0m)
            throw new ArgumentOutOfRangeException(nameof(servings), "Servings must be above zero.");

        var usage = new Dictionary<Guid, decimal>();
        foreach (var line in lines)
        {
            var quantity = line.QuantityPerServing * servings;
            usage[line.IngredientId] = usage.TryGetValue(line.IngredientId, out var already) ? already + quantity : quantity;
        }
        return usage;
    }

    /// <summary>The cost of one serving: sum of (quantity x ingredient average cost).</summary>
    public static decimal CostPerServing(IEnumerable<(decimal Quantity, decimal UnitCost)> lines)
    {
        var cost = 0m;
        foreach (var (quantity, unitCost) in lines)
            cost += quantity * unitCost;
        return cost;
    }
}

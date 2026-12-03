using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sales;

/// <summary>
/// Expands what is being sold down to the stock it really uses. A drink's recipe may name another drink (a mixed cup:
/// half mango juice, half strawberry juice), so the deduction walks each level, multiplies the quantities, sums per
/// ingredient and rounds once at the end — never at each level, which would drift the stock.
/// </summary>
public static class RecipeExpansion
{
    /// <summary>A mixed cup names drinks that name ingredients; three levels is already generous, and the cap stops a bad recipe.</summary>
    public const int MaxDepth = 4;

    public static async Task<IReadOnlyDictionary<Guid, decimal>> ToIngredientsAsync(
        IReadOnlyDictionary<Guid, decimal> startingQuantities,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<RecipeLine>>> loadRecipes,
        CancellationToken cancellationToken = default)
    {
        var leaves = new Dictionary<Guid, decimal>();
        var visited = new HashSet<Guid>(startingQuantities.Keys);
        var current = new Dictionary<Guid, decimal>(startingQuantities);

        for (var depth = 0; depth < MaxDepth && current.Count > 0; depth++)
        {
            var recipes = await loadRecipes(current.Keys.ToList(), cancellationToken);
            var byProduct = recipes.GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g => g.ToList());
            var next = new Dictionary<Guid, decimal>();

            foreach (var (productId, quantity) in current)
            {
                // No recipe: this is a real stock item, so its own row is what the sale consumes.
                if (!byProduct.TryGetValue(productId, out var lines))
                {
                    leaves[productId] = leaves.GetValueOrDefault(productId) + quantity;
                    continue;
                }
                foreach (var line in lines)
                {
                    var needed = line.Quantity * quantity;
                    next[line.IngredientId] = next.GetValueOrDefault(line.IngredientId) + needed;
                }
            }

            foreach (var id in next.Keys)
                if (!visited.Add(id))
                    throw new BusinessRuleValidationException("A drink's recipe refers back to itself. Fix the recipe before selling it.");

            current = next;
        }

        if (current.Count > 0)
            throw new BusinessRuleValidationException($"A drink's recipe is nested more than {MaxDepth} levels deep. Simplify it before selling it.");

        // One rounding, at the end, on the total the sale really consumes.
        return leaves.ToDictionary(
            pair => pair.Key,
            pair => decimal.Round(pair.Value, 3, MidpointRounding.AwayFromZero));
    }
}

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
        // One load per level, as before: walk the graph first, then expand it. The recipes are read level by level so a
        // wide invoice still costs one round trip per depth, not one per product.
        var graph = new Dictionary<Guid, List<RecipeLine>>();
        var frontier = startingQuantities.Keys.ToHashSet();
        var loaded = new HashSet<Guid>();
        // One extra read identifies the leaf after the last allowed recipe level. A non-empty
        // frontier alone does not mean another recipe exists: it may contain only raw ingredients.
        for (var depth = 0; depth <= MaxDepth && frontier.Count > 0; depth++)
        {
            var recipes = await loadRecipes(frontier.ToList(), cancellationToken);
            var byProduct = recipes.GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g => g.ToList());
            var next = new HashSet<Guid>();
            foreach (var id in frontier)
            {
                loaded.Add(id);
                if (!byProduct.TryGetValue(id, out var lines))
                    continue;
                graph[id] = lines;
                foreach (var line in lines)
                    next.Add(line.IngredientId);
            }
            frontier = next.Where(id => !loaded.Contains(id)).ToHashSet();
        }

        if (frontier.Count > 0)
            throw new BusinessRuleValidationException($"A drink's recipe is nested more than {MaxDepth} levels deep. Simplify it before selling it.");

        // The cycle check belongs to the branch being expanded, not to the whole walk (review: one global set refused
        // legitimate menus). A drink that is sold on its own and also poured into a mix is not a cycle; a drink that
        // appears inside its own recipe is. Two ordinary shapes used to be refused with a message blaming the owner's
        // recipe: a mixed cup sold next to one of its own juices, and a diamond inside one drink (mojito -> soda + mix,
        // mix -> soda + lime).
        var leaves = new Dictionary<Guid, decimal>();
        var ancestors = new List<Guid>(MaxDepth + 1);
        void Expand(Guid id, decimal quantity)
        {
            if (!graph.TryGetValue(id, out var lines))
            {
                leaves[id] = leaves.GetValueOrDefault(id) + quantity;
                return;
            }
            if (ancestors.Contains(id))
                throw new BusinessRuleValidationException("A drink's recipe refers back to itself. Fix the recipe before selling it.");
            // Breadth-first loading depth is not recipe depth when this invoice also sells a
            // nested drink directly. Enforce the cap on every expansion path, independently.
            if (ancestors.Count >= MaxDepth)
                throw new BusinessRuleValidationException($"A drink's recipe is nested more than {MaxDepth} levels deep. Simplify it before selling it.");
            ancestors.Add(id);
            foreach (var line in lines)
                Expand(line.IngredientId, line.Quantity * quantity);
            ancestors.RemoveAt(ancestors.Count - 1);
        }

        foreach (var (productId, quantity) in startingQuantities)
            Expand(productId, quantity);

        // One rounding, at the end, on the total the sale really consumes.
        return leaves.ToDictionary(
            pair => pair.Key,
            pair => decimal.Round(pair.Value, 3, MidpointRounding.AwayFromZero));
    }
}

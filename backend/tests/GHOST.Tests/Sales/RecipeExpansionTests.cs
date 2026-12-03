using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Sales;

/// <summary>
/// A cup that mixes two drinks (owner, 3 Dec 2026): the sold product's recipe names other drinks, and each of those names
/// its own ingredients. The deduction must reach the real ingredients, sum them per ingredient, and round once at the end.
/// </summary>
public sealed class RecipeExpansionTests
{
    private static readonly Guid Water = Guid.NewGuid();
    private static readonly Guid Mango = Guid.NewGuid();
    private static readonly Guid Milk = Guid.NewGuid();

    private static RecipeLine Line(Guid product, Guid ingredient, decimal quantity)
        => RecipeLine.Create(product, ingredient, quantity);

    /// <summary>mango juice: 100 mango + 50 water · strawberry juice: 80 strawberry + 40 water · mix: 0.5 of each juice</summary>
    private static Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<RecipeLine>>> Catalog(
        Guid mangoJuice, Guid strawberryJuice, Guid mix, Guid strawberry)
        => (ids, _) => Task.FromResult<IReadOnlyList<RecipeLine>>(new List<RecipeLine>
        {
            Line(mangoJuice, Mango, 100m),
            Line(mangoJuice, Water, 50m),
            Line(strawberryJuice, strawberry, 80m),
            Line(strawberryJuice, Water, 40m),
            Line(mix, mangoJuice, 0.5m),
            Line(mix, strawberryJuice, 0.5m),
        }.Where(l => ids.Contains(l.ProductId)).ToList());

    [Fact]
    public async Task One_mixed_cup_deducts_half_of_each_juice_and_the_water_once()
    {
        var mangoJuice = Guid.NewGuid(); var strawberryJuice = Guid.NewGuid(); var mix = Guid.NewGuid(); var strawberry = Guid.NewGuid();

        var leaves = await RecipeExpansion.ToIngredientsAsync(
            new Dictionary<Guid, decimal> { [mangoJuice] = 0.5m, [strawberryJuice] = 0.5m },
            Catalog(mangoJuice, strawberryJuice, mix, strawberry));

        Assert.Equal(50m, leaves[Mango]);
        Assert.Equal(40m, leaves[strawberry]);
        // 25 from the mango juice + 20 from the strawberry juice, summed before any rounding.
        Assert.Equal(45m, leaves[Water]);
        Assert.Equal(3, leaves.Count);
    }

    [Fact]
    public async Task Two_mixed_cups_double_every_component()
    {
        var mangoJuice = Guid.NewGuid(); var strawberryJuice = Guid.NewGuid(); var mix = Guid.NewGuid(); var strawberry = Guid.NewGuid();

        var leaves = await RecipeExpansion.ToIngredientsAsync(
            new Dictionary<Guid, decimal> { [mangoJuice] = 1m, [strawberryJuice] = 1m },
            Catalog(mangoJuice, strawberryJuice, mix, strawberry));

        Assert.Equal(100m, leaves[Mango]);
        Assert.Equal(80m, leaves[strawberry]);
        Assert.Equal(90m, leaves[Water]);
    }

    [Fact]
    public async Task An_ingredient_without_a_recipe_is_its_own_stock()
    {
        var can = Guid.NewGuid();
        var drink = Guid.NewGuid();

        var leaves = await RecipeExpansion.ToIngredientsAsync(
            new Dictionary<Guid, decimal> { [drink] = 1m },
            (ids, _) => Task.FromResult<IReadOnlyList<RecipeLine>>(ids.Contains(drink)
                ? new List<RecipeLine> { Line(drink, can, 1m) }
                : new List<RecipeLine>()));

        Assert.Equal(1m, Assert.Single(leaves).Value);
        Assert.True(leaves.ContainsKey(can));
    }

    [Fact]
    public async Task A_recipe_that_refers_to_itself_is_refused()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<RecipeLine>>> loop = (ids, _) =>
            Task.FromResult<IReadOnlyList<RecipeLine>>(new List<RecipeLine> { Line(a, b, 1m), Line(b, a, 1m) }
                .Where(l => ids.Contains(l.ProductId)).ToList());

        await Assert.ThrowsAsync<BusinessRuleValidationException>(() =>
            RecipeExpansion.ToIngredientsAsync(new Dictionary<Guid, decimal> { [a] = 1m }, loop));
    }

    [Fact]
    public async Task Quantities_are_rounded_once_at_the_end_to_three_decimals()
    {
        // Half a cup of each of two drinks that both use 1 g of the same spice: 0.5 g + 0.5 g = 1 g exactly.
        // Rounding each contribution on its own would give 1 g + 1 g = 2 g and quietly double the stock movement.
        var drinkA = Guid.NewGuid(); var drinkB = Guid.NewGuid(); var spice = Guid.NewGuid();

        var leaves = await RecipeExpansion.ToIngredientsAsync(
            new Dictionary<Guid, decimal> { [drinkA] = 0.5m, [drinkB] = 0.5m },
            (ids, _) => Task.FromResult<IReadOnlyList<RecipeLine>>(
                new List<RecipeLine> { Line(drinkA, spice, 1m), Line(drinkB, spice, 1m) }
                    .Where(l => ids.Contains(l.ProductId)).ToList()));

        Assert.Equal(1.0m, leaves[spice]);
    }
}

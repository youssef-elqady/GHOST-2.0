using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Recipe;

/// <summary>
/// Recipe and staff-consumption rules, category "Recipe": a drink takes its ingredients per serving, ingredients may go
/// below zero ("sell and flag"), a recipe line is worth three decimals, and a staff take is charged at the staff price.
/// </summary>
public sealed class RecipeTests
{
    [Fact]
    public void Ingredient_usage_matches_the_oracle_over_50_servings_counts()
    {
        var random = new DeterministicRandom(606060);
        for (var i = 0; i < 50; i++)
        {
            var coffee = TestWorld.Ingredient("بن", 5000m, 0.4m);
            var milk = TestWorld.Ingredient("لبن", 5000m, 0.02m);
            var drink = TestWorld.Sellable("كابتشينو", 35m, stock: 0);

            var coffeePerCup = random.Next(1, 20);
            var milkPerCup = random.Next(1, 200);
            var servings = random.Next(1, 10);

            var usage = RecipeRules.Usage(new[]
            {
                new RecipeLineRule(coffee.Id, coffeePerCup),
                new RecipeLineRule(milk.Id, milkPerCup),
            }, servings);

            var shift = TestWorld.OpenShift();
            coffee.ConsumeForRecipe(usage[coffee.Id], TestWorld.Staff, "بيع كابتشينو", shift.Id, nameof(Sale), Guid.NewGuid());
            milk.ConsumeForRecipe(usage[milk.Id], TestWorld.Staff, "بيع كابتشينو", shift.Id, nameof(Sale), Guid.NewGuid());

            Assert.Equal(5000m - coffeePerCup * servings, coffee.StockQuantity);
            Assert.Equal(5000m - milkPerCup * servings, milk.StockQuantity);
        }
    }

    [Fact]
    public void An_ingredient_may_go_below_zero_so_the_admin_sees_it()
    {
        var coffee = TestWorld.Ingredient("بن", 10m, 0.4m);
        var shift = TestWorld.OpenShift();
        coffee.ConsumeForRecipe(15m, TestWorld.Staff, "بيع", shift.Id, nameof(Sale), Guid.NewGuid());

        Assert.Equal(-5m, coffee.StockQuantity);
        Assert.Equal(GHOST.Domain.Entities.StockLevel.Critical, coffee.StockLevel);
    }

    [Fact]
    public void The_cost_of_one_serving_matches_the_oracle()
    {
        var random = new DeterministicRandom(717171);
        for (var i = 0; i < 50; i++)
        {
            var lines = new List<(decimal Quantity, decimal UnitCost)>();
            var recipe = new List<RecipeLineRule>();
            for (var l = 0; l < random.Next(1, 5); l++)
            {
                var quantity = random.NextDecimal(1, 200, 3);
                var cost = random.NextDecimal(1, 500, 4) / 1000m;
                lines.Add((quantity, cost));
                recipe.Add(new RecipeLineRule(Guid.NewGuid(), quantity));
            }
            Assert.Equal(RecipeRules.CostPerServing(lines), lines.Sum(l => l.Quantity * l.UnitCost));
        }
    }

    [Fact]
    public void A_product_waiting_for_a_price_cannot_be_used_by_a_recipe()
    {
        var pending = Product.CreatePendingPricing("صنف", null, "فئة", "قطعة", TestWorld.Admin);
        Assert.Throws<BusinessRuleValidationException>(() =>
            pending.ConsumeForRecipe(1m, TestWorld.Admin, "وصفة", null, nameof(Sale), Guid.NewGuid()));
    }

    [Fact]
    public void A_recipe_line_refuses_itself_zero_and_more_than_three_decimals()
    {
        var drink = Guid.NewGuid();
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(drink, drink, 1m));
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(drink, Guid.NewGuid(), 0m));
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(drink, Guid.NewGuid(), -1m));
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(drink, Guid.NewGuid(), 1.2345m));
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(drink, Guid.NewGuid(), 100001m));

        var line = RecipeLine.Create(drink, Guid.NewGuid(), 12.345m);
        Assert.Equal(12.345m, line.Quantity);
        line.Deactivate();
        Assert.False(line.IsActive);
        line.Reactivate();
        Assert.True(line.IsActive);
    }

    [Fact]
    public void An_ingredient_is_never_sold_directly_and_always_tracks_stock()
    {
        var ingredient = Product.CreateIngredient("سكر", "g", TestWorld.Admin, IngredientUnitKind.Weight);
        Assert.True(ingredient.IsIngredient);
        Assert.False(ingredient.IsSellable);
        Assert.Equal("جم", ingredient.Unit);
        Assert.Throws<BusinessRuleValidationException>(() => ingredient.SetTrackStock(false));
        Assert.Throws<BusinessRuleValidationException>(() => ingredient.ApproveRecipe(TestWorld.Admin));
    }

    [Fact]
    public void An_ingredient_pack_needs_a_name_and_a_size_together()
    {
        var ingredient = Product.CreateIngredient("لبن", "ml", TestWorld.Admin, IngredientUnitKind.Volume);
        ingredient.DefineIngredientUnit(IngredientUnitKind.Volume, "كرتونة", 1000m);
        Assert.Equal("كرتونة", ingredient.PackName);
        Assert.Equal(1000m, ingredient.PackSize);

        ingredient.SetPack("كرتونة", null);
        Assert.Null(ingredient.PackName);
        Assert.Null(ingredient.PackSize);
        Assert.Throws<BusinessRuleValidationException>(() => ingredient.SetPack("كرتونة", 0m));
        Assert.Throws<BusinessRuleValidationException>(() => ingredient.SetPack("كرتونة", 1.2345m));
    }

    [Fact]
    public void A_staff_take_is_charged_at_the_staff_price_and_a_reversal_mirrors_it()
    {
        var take = StaffConsumption.Record(TestWorld.Staff, Guid.NewGuid(), 2.5m, 12.5m, 4m,
            new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.FromHours(2)), TestWorld.Admin, note: "مشروب");

        Assert.Equal(31.25m, take.Amount);
        Assert.Equal(10m, take.Cost);
        Assert.False(take.IsReversal);

        var reversal = StaffConsumption.Reverse(take, TestWorld.Admin, "خطأ");
        Assert.True(reversal.IsReversal);
        Assert.Equal(take.Amount, reversal.Amount);
        Assert.Equal(take.Quantity, reversal.Quantity);
        Assert.Throws<BusinessRuleValidationException>(() => StaffConsumption.Reverse(reversal, TestWorld.Admin));
    }

    [Fact]
    public void A_staff_take_refuses_a_bad_quantity_or_a_negative_price()
    {
        var now = new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.FromHours(2));
        Assert.Throws<BusinessRuleValidationException>(() =>
            StaffConsumption.Record(TestWorld.Staff, Guid.NewGuid(), 0m, 10m, 4m, now, TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() =>
            StaffConsumption.Record(TestWorld.Staff, Guid.NewGuid(), 1m, -1m, 4m, now, TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() =>
            StaffConsumption.Record(TestWorld.Staff, Guid.NewGuid(), 1.2345m, 10m, 4m, now, TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() =>
            StaffConsumption.Record(Guid.Empty, Guid.NewGuid(), 1m, 10m, 4m, now, TestWorld.Admin));
    }
}

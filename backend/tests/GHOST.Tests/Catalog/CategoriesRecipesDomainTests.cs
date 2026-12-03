using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using Xunit;

namespace GHOST.Tests.Catalog;

public sealed class CategoriesRecipesDomainTests
{
    private static readonly Guid User = Guid.NewGuid();

    [Fact]
    public void Ingredient_is_marked_and_not_sellable()
    {
        var i = Product.CreateIngredient("ليمون", "kg", User);
        Assert.True(i.IsIngredient);
        Assert.False(i.IsSellable);
        Assert.Equal(0m, i.SalePrice);
    }

    [Fact]
    public void Recipe_consumption_may_take_an_ingredient_below_zero_and_records_a_movement()
    {
        var i = Product.CreateIngredient("ليمون", "kg", User);
        var m = i.ConsumeForRecipe(0.25m, User, "Sale INV-1", Guid.NewGuid(), "Sale", Guid.NewGuid());
        Assert.Equal(-0.25m, i.StockQuantity);
        Assert.Equal(-0.25m, m.BalanceAfter);
        Assert.Equal(StockMovementType.RecipeConsumption, m.Type);
    }

    [Fact]
    public void Recipe_consumption_refuses_a_product_that_cannot_be_sold_and_bad_quantities()
    {
        // A product that is neither an ingredient nor on sale yet has no business being poured into a drink.
        var pending = Product.CreatePendingPricing("بيبسي", null, "مشروبات جاهزة", "piece", User);
        Assert.Throws<BusinessRuleValidationException>(() => pending.ConsumeForRecipe(1, User, "x", null, "Sale", Guid.NewGuid()));
        // A can that is sold on its own keeps one stock row and may be used by a recipe (owner's rule, 3 Dec 2026).
        var soldCan = Product.CreateActive("كانز صودا", null, null, "مشروبات جاهزة", "piece", 20m, User);
        soldCan.ApplyMovement(StockMovementType.Purchase, 5, User, "seed", unitCost: 8m);
        var m2 = soldCan.ConsumeForRecipe(1, User, "x", null, "Sale", Guid.NewGuid());
        Assert.Equal(4m, soldCan.StockQuantity);
        Assert.Equal(StockMovementType.RecipeConsumption, m2.Type);
        var i = Product.CreateIngredient("سكر", "kg", User);
        Assert.Throws<BusinessRuleValidationException>(() => i.ConsumeForRecipe(0, User, "x", null, "Sale", Guid.NewGuid()));
        Assert.Throws<BusinessRuleValidationException>(() => i.ConsumeForRecipe(0.0001m, User, "x", null, "Sale", Guid.NewGuid()));
    }

    [Fact]
    public void Recipe_line_needs_a_positive_quantity_with_three_decimals_at_most()
    {
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(Guid.NewGuid(), Guid.NewGuid(), 0));
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(Guid.NewGuid(), Guid.NewGuid(), -1));
        Assert.Throws<BusinessRuleValidationException>(() => RecipeLine.Create(Guid.NewGuid(), Guid.NewGuid(), 0.0001m));
        var line = RecipeLine.Create(Guid.NewGuid(), Guid.NewGuid(), 0.5m);
        line.SetQuantity(2m);
        Assert.Equal(2m, line.Quantity);
    }

    [Fact]
    public void Category_folds_its_name_and_validates_the_icon()
    {
        var c = ProductCategory.Create("  مشروبات   جاهزة ", "cup-soda", 1);
        Assert.Equal("مشروبات جاهزة", c.Name);
        Assert.Throws<BusinessRuleValidationException>(() => ProductCategory.Create("x", "not-an-icon", 1));
        Assert.Throws<BusinessRuleValidationException>(() => ProductCategory.Create("   ", "plus", 1));
        c.Rename("مشروبات جاهزه");
        Assert.Equal(ProductCategory.Create("مشروبات جاهزة", null, 0).NormalizedName, c.NormalizedName);
    }

    [Fact]
    public void Moving_a_product_changes_only_its_category()
    {
        var p = Product.CreateActive("بيبسي", null, null, "قديم", "piece", 20m, User);
        p.MoveToCategory("سناكس");
        Assert.Equal("سناكس", p.Category);
        Assert.Throws<BusinessRuleValidationException>(() => p.MoveToCategory(" "));
    }
}

/// <summary>Nothing is ever deleted: a removed recipe line stays in the row set, inactive, and reads skip it.</summary>
public sealed class RecipeSoftDeleteTests
{
    [Fact]
    public void Deactivate_KeepsTheRow_ReactivateBringsItBack()
    {
        var product = Guid.NewGuid();
        var ingredient = Guid.NewGuid();
        var line = RecipeLine.Create(product, ingredient, 2m);

        line.Deactivate();
        Assert.False(line.IsActive);

        line.Deactivate(); // idempotent
        Assert.False(line.IsActive);

        line.Reactivate();
        Assert.True(line.IsActive);
        line.SetQuantity(3m);
        Assert.Equal(3m, line.Quantity);
    }

    [Fact]
    public void Customer_UpdateKeepsHistory_DeactivateHidesWithoutDeleting()
    {
        var customer = Customer.Create("أحمد", "0100", Guid.NewGuid());
        customer.Update("أحمد محمد", null);
        Assert.Equal("أحمد محمد", customer.Name);
        Assert.Null(customer.Phone);

        customer.Deactivate();
        Assert.False(customer.IsActive);
        customer.Deactivate();
        Assert.False(customer.IsActive);
        customer.Reactivate();
        Assert.True(customer.IsActive);
    }
}

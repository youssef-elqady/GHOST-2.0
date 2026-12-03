using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Pack sizes (owner, 3 Dec 2026): an ingredient arrives in cartons, bags and boxes, so the pack and its size are stored
/// on the product and every stock number stays in the base unit (مل / جم / قطعة).
/// </summary>
public sealed class ProductPackTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static Product Ingredient() => Product.CreateIngredient("لبن سائل", "مل", Admin);

    [Fact]
    public void A_pack_is_a_name_and_a_size_in_the_base_unit()
    {
        var milk = Ingredient();

        milk.SetPack("كرتونة", 1000m);

        Assert.Equal("كرتونة", milk.PackName);
        Assert.Equal(1000m, milk.PackSize);
    }

    [Fact]
    public void A_pack_size_must_be_above_zero_and_have_at_most_three_decimals()
    {
        var milk = Ingredient();

        Assert.Throws<BusinessRuleValidationException>(() => milk.SetPack("كرتونة", 0m));
        Assert.Throws<BusinessRuleValidationException>(() => milk.SetPack("كرتونة", -1m));
        Assert.Throws<BusinessRuleValidationException>(() => milk.SetPack("كرتونة", 1.0001m));
    }

    [Fact]
    public void Clearing_the_pack_leaves_the_item_on_its_base_unit()
    {
        var milk = Ingredient();
        milk.SetPack("كرتونة", 1000m);

        milk.SetPack(null, null);

        Assert.Null(milk.PackName);
        Assert.Null(milk.PackSize);
    }
}

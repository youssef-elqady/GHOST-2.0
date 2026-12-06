using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Oracle.Tests.Support;

/// <summary>Small builders shared by the rule tests, so each test reads as the rule it checks.</summary>
internal static class TestWorld
{
    public static readonly Guid Staff = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Admin = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid OtherStaff = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public static Shift OpenShift(decimal openingCash = 100m, DateOnly? day = null)
        => new BusinessDay(day ?? new DateOnly(2026, 12, 6)).OpenShift(Staff, openingCash);

    public static Product Sellable(string name, decimal price, decimal stock = 0m, decimal unitCost = 5m)
    {
        var product = Product.CreateActive(name, null, null, "مشروبات", "علبة", price, Admin);
        if (stock > 0m)
            product.ApplyMovement(StockMovementType.Purchase, stock, Admin, "seed", unitCost: unitCost);
        return product;
    }

    public static Product Untracked(string name, decimal price)
        => Product.CreateActive(name, null, null, "خدمات", "قطعة", price, Admin, trackStock: false);

    public static Product Ingredient(string name, decimal stock, decimal unitCost)
    {
        var ingredient = Product.CreateIngredient(name, "g", Admin, IngredientUnitKind.Weight);
        if (stock > 0m)
            ingredient.ApplyMovement(StockMovementType.Purchase, stock, Admin, "seed", unitCost: unitCost);
        return ingredient;
    }

    public static Sale Checkout(Shift shift, params (Product Product, decimal Quantity)[] lines)
        => Sale.CheckoutCash(
            shift,
            Staff,
            $"GS-{Guid.NewGuid():N}"[..12],
            lines.Select(l => new Sale.ProductLine(l.Product, l.Quantity)).ToArray(),
            gaming: null,
            discount: null,
            idempotencyKey: null);
}

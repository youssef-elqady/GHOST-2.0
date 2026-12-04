using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.V2;

/// <summary>
/// A drink that is prepared from a recipe is never a stock item of its own: the owner's rule on 3 Dec 2026 was
/// "a made drink never enters stock as a whole; its ingredients do" (the stock-intake screen refuses to receive one).
/// The sale and the refund have to follow the same rule, otherwise a made drink that still carries the stock flag
/// (any client can create one, and an older one may already exist) cannot be sold at all: the invoice tries to take
/// one cup out of a stock row that was never filled, and refuses the sale with "Insufficient stock".
/// </summary>
public sealed class RecipeDrinkStockTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static Shift OpenShift() => new BusinessDay(new DateOnly(2026, 12, 4)).OpenShift(Staff, 500m);

    private static Product Ingredient(string name, decimal quantity, decimal cost)
    {
        var ingredient = Product.CreateIngredient(name, "g", Admin);
        ingredient.ApplyMovement(StockMovementType.Purchase, quantity, Admin, "seed", unitCost: cost);
        return ingredient;
    }

    private static Product MadeDrink(string name, decimal price)
        => Product.CreateActive(name, null, null, "مشروبات ساخنة", "كوب", price, Admin);

    [Fact]
    public void A_made_drink_is_sellable_when_its_own_stock_row_is_empty()
    {
        var shift = OpenShift();
        Ingredient("بن", 1000m, 0.2m);
        var cappuccino = MadeDrink("كابتشينو", 30m);
        Assert.True(cappuccino.TrackStock, "the product was created with the stock flag on, which is the case this test covers");
        Assert.Equal(0m, cappuccino.StockQuantity);

        var sale = Sale.CheckoutCash(
            shift, Staff, "GS-2026-00001", new[] { new Sale.ProductLine(cappuccino, 1, 0.4m, IsMade: true) }, null, null, null);

        Assert.Equal(30m, sale.Total);
        Assert.Equal(0m, cappuccino.StockQuantity); // a made drink has no stock of its own to move
        Assert.Equal(530m, shift.ExpectedCash);
    }

    [Fact]
    public void Refunding_a_made_drink_never_puts_the_drink_itself_back_into_stock()
    {
        var shift = OpenShift();
        var cappuccino = MadeDrink("كابتشينو", 30m);
        var sale = Sale.CheckoutCash(
            shift, Staff, "GS-2026-00002", new[] { new Sale.ProductLine(cappuccino, 2, 0.4m, IsMade: true) }, null, null, null);
        var products = new Dictionary<Guid, Product> { [cappuccino.Id] = cappuccino };

        sale.RefundAll(Admin, "العميل غيّر رأيه", returnToStock: true, shift, products, new HashSet<Guid> { cappuccino.Id });

        Assert.Equal(SaleStatus.Refunded, sale.Status);
        Assert.Equal(0m, cappuccino.StockQuantity);
    }

    [Fact]
    public void A_packaged_product_still_moves_its_own_stock_and_comes_back_on_a_refund()
    {
        var shift = OpenShift();
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 15m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "seed", unitCost: 8m);
        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-00003", new[] { new Sale.ProductLine(cola, 2) }, null, null, null);
        Assert.Equal(8m, cola.StockQuantity);

        sale.RefundAll(Admin, "مرتجع", returnToStock: true, shift, new Dictionary<Guid, Product> { [cola.Id] = cola });

        Assert.Equal(10m, cola.StockQuantity);
    }
}

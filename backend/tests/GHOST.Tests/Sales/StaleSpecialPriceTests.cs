using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sales;

/// <summary>
/// A special price is a discount on the shelf price, and the special-price screen refuses one above the normal price.
/// A later price cut can leave a special price above the shelf price, and the till must then charge the shelf price:
/// the special customer must never pay more than everyone else, and no "special price given" is recorded.
/// </summary>
public sealed class StaleSpecialPriceTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();

    private static Shift OpenShift() => new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Staff, 500m);

    private static Product Drink(string name, decimal price)
    {
        var drink = Product.CreateActive(name, null, null, "مشروبات", "علبة", price, Admin);
        drink.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 5m);
        return drink;
    }

    [Fact]
    public void A_special_price_below_the_shelf_price_is_charged_and_its_difference_recorded()
    {
        var shift = OpenShift();
        var cola = Drink("كولا", 20m);
        cola.SetSpecialPrice(15m);

        var sale = Sale.CheckoutCash(
            shift, Staff, "GS-2026-00001", new[] { new Sale.ProductLine(cola, 3) }, null, null, null,
            customerId: Customer, specialPrice: true);

        var item = Assert.Single(sale.Items);
        Assert.Equal(15m, item.UnitPrice);
        Assert.Equal(20m, item.NormalUnitPrice);
        Assert.Equal(15m, sale.SpecialPriceDifference);
        Assert.Equal(45m, sale.Total);
    }

    [Fact]
    public void A_special_price_left_above_the_shelf_price_is_not_charged()
    {
        var shift = OpenShift();
        var cola = Drink("كولا", 20m);
        cola.SetSpecialPrice(15m);
        cola.SetSalePrice(12m, Admin, "عرض");

        var sale = Sale.CheckoutCash(
            shift, Staff, "GS-2026-00002", new[] { new Sale.ProductLine(cola, 3) }, null, null, null,
            customerId: Customer, specialPrice: true);

        var item = Assert.Single(sale.Items);
        Assert.Equal(12m, item.UnitPrice);
        Assert.Null(item.NormalUnitPrice);
        Assert.Equal(0m, sale.SpecialPriceDifference);
        Assert.Equal(36m, sale.Total);
    }
}

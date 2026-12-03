using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.V2;

/// <summary>
/// Audit part 3 (prompt §7): inventory as a financial asset. Every balance below is computed by hand from the
/// movement list (opening + purchases + returns + positive adjustments - sales - waste - negative adjustments),
/// never by asking the product for its own answer.
/// </summary>
public sealed class InventoryIntegrityAuditTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static Shift OpenShift(decimal opening = 100m)
        => new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, opening);

    private static Product Tracked(string name, decimal price, decimal qty, decimal cost)
    {
        var p = Product.CreateActive(name, null, null, "Drinks", "can", price, Admin);
        p.ApplyMovement(StockMovementType.Purchase, qty, Admin, "seed", unitCost: cost);
        return p;
    }

    [Fact]
    public void Balance_identity_holds_across_every_movement_kind_and_each_running_balance_matches()
    {
        var shift = OpenShift(1_000m);
        var cola = Tracked("Cola", 20m, 10, 12m);   // opening 10 @12

        cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "second delivery", unitCost: 18m); // 20
        cola.ApplyMovement(StockMovementType.Sale, 3, Staff, "sale", shiftId: shift.Id);             // 17
        cola.ApplyMovement(StockMovementType.Waste, 1, Staff, "broken can");                          // 16
        cola.ApplyMovement(StockMovementType.Expired, 1, Staff, "past date");                         // 15
        cola.ApplyStocktakeAdjustment(-2m, Admin, "counted 13", Guid.NewGuid());                      // 13
        cola.ApplyMovement(StockMovementType.SaleReturn, 1, Admin, "refund", shiftId: shift.Id);      // 14

        // hand-computed closing: 10 + 10 - 3 - 1 - 1 - 2 + 1 = 14
        Assert.Equal(14m, cola.StockQuantity);

        // and every stored movement carries the running balance the hand calculation gives at that point
        var expectedBalances = new[] { 10m, 20m, 17m, 16m, 15m, 13m, 14m };
        Assert.Equal(expectedBalances, cola.Movements.Select(m => m.BalanceAfter).ToArray());
    }

    [Fact]
    public void Weighted_average_cost_follows_purchases_and_is_untouched_by_sales()
    {
        var shift = OpenShift();
        var cola = Tracked("Cola", 20m, 10, 12m);
        Assert.Equal(12m, cola.AvgCost);

        cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "delivery", unitCost: 18m);
        // (10 * 12 + 10 * 18) / 20 = 15
        Assert.Equal(15m, cola.AvgCost);

        cola.ApplyMovement(StockMovementType.Sale, 5, Staff, "sale", shiftId: shift.Id);
        Assert.Equal(15m, cola.AvgCost); // a sale takes cost out, it does not change the average

        // reversing the purchase takes its value back out at its own cost: (15 * 15) - (10 * 18) = 45 over 5 units = 9.
        // The arithmetic is the documented one (value out with the goods); it does NOT return to the original 12 because
        // 5 units were already sold at the blended 15. Recorded as an audit observation (GHOST-A3-01): after a partial
        // sale plus a full purchase reversal the average drifts below the original cost, which can flatter margin
        // reports on the units that are left. Sales themselves are unaffected: each invoice line freezes its own cost.
        cola.ApplyMovement(StockMovementType.PurchaseReversal, 10, Admin, "returned to supplier", unitCost: 18m);
        Assert.Equal(9m, cola.AvgCost);
        Assert.Equal(5m, cola.StockQuantity);
    }

    [Fact]
    public void A_sale_cannot_take_stock_below_zero_and_moves_nothing_when_refused()
    {
        var shift = OpenShift();
        var cola = Tracked("Cola", 20m, 10, 12m);

        var ex = Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.Sale, 11, Staff, "too many", shiftId: shift.Id));
        Assert.Contains("Insufficient stock", ex.Message);

        Assert.Equal(10m, cola.StockQuantity);
        Assert.Single(cola.Movements); // only the seed purchase
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public void A_stocktake_adjustment_can_add_or_remove_but_never_below_zero()
    {
        var cola = Tracked("Cola", 20m, 10, 12m);

        cola.ApplyStocktakeAdjustment(2m, Admin, "found 12", Guid.NewGuid());
        Assert.Equal(12m, cola.StockQuantity);

        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyStocktakeAdjustment(-13m, Admin, "counted -1", Guid.NewGuid()));
        Assert.Equal(12m, cola.StockQuantity);

        // a zero difference is not a movement
        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyStocktakeAdjustment(0m, Admin, "nothing", Guid.NewGuid()));
    }

    [Fact]
    public void Recipe_consumption_is_the_exact_recipe_quantity_and_may_flag_negative_per_the_documented_decision()
    {
        // Ingredient: syrup, 1000 ml. Recipe: 30 ml per drink. Selling 3 drinks consumes 3 * 30 = 90 ml.
        var syrup = Product.CreateIngredient("Syrup", "ml", Admin);
        syrup.ApplyMovement(StockMovementType.Purchase, 1_000m, Admin, "seed", unitCost: 0.5m);
        syrup.ConsumeForRecipe(90m, Admin, "3 x drink", null, "Sale", Guid.NewGuid());
        Assert.Equal(910m, syrup.StockQuantity);

        // The owner's decision: recipe consumption never refuses, the balance may go below zero so the admin
        // sees what to restock ("sell and flag"). Recorded here as a deliberate deviation from "no negative stock".
        syrup.ConsumeForRecipe(950m, Admin, "1 x drink past the stock", null, "Sale", Guid.NewGuid());
        Assert.Equal(-40m, syrup.StockQuantity);
        Assert.Contains(syrup.Movements, m => m.Type == StockMovementType.RecipeConsumption && m.QtyDelta == -950m);

        // A product that is neither an ingredient nor on sale can never be consumed by a recipe.
        var pending = Product.CreatePendingPricing("Cola", null, "Drinks", "can", Admin);
        Assert.Throws<BusinessRuleValidationException>(() =>
            pending.ConsumeForRecipe(1m, Admin, "no", null, "Sale", Guid.NewGuid()));
        // A can that is also sold on its own is one stock row and may be poured into a drink.
        var cola = Tracked("Cola", 20m, 10, 12m);
        cola.ConsumeForRecipe(1m, Admin, "poured into a mojito", null, "Sale", Guid.NewGuid());
        Assert.Equal(9m, cola.StockQuantity);
    }

    [Fact]
    public void A_refund_only_restores_stock_when_the_rule_says_so_and_only_once()
    {
        var shift = OpenShift(500m);
        var cola = Tracked("Cola", 20m, 10, 12m);
        var products = new Dictionary<Guid, Product> { [cola.Id] = cola };

        var keptGoods = Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) }, null, null, null);
        Assert.Equal(8m, cola.StockQuantity);
        keptGoods.RefundAll(Admin, "customer kept the drinks", returnToStock: false, shift, products);
        Assert.Equal(8m, cola.StockQuantity); // goods stayed with the customer: stock is NOT restored

        var returned = Sale.CheckoutCash(shift, Staff, "GS-2", new[] { new Sale.ProductLine(cola, 2) }, null, null, null);
        Assert.Equal(6m, cola.StockQuantity);
        returned.RefundAll(Admin, "returned", returnToStock: true, shift, products);
        Assert.Equal(8m, cola.StockQuantity); // restored exactly once
    }

    [Fact]
    public void An_ingredient_can_never_be_sold_as_a_product()
    {
        var salt = Product.CreateIngredient("Salt", "g", Admin);
        salt.ApplyMovement(StockMovementType.Purchase, 100m, Admin, "seed", unitCost: 0.1m);

        // an ingredient has no sale price (PendingPricing), so a sale movement is refused and stock stays put
        Assert.Throws<BusinessRuleValidationException>(() =>
            salt.ApplyMovement(StockMovementType.Sale, 1, Staff, "not sellable stock"));
        Assert.Equal(100m, salt.StockQuantity);
    }

    [Fact]
    public void Movement_quantities_must_be_positive_with_at_most_three_decimals()
    {
        var cola = Tracked("Cola", 20m, 10, 12m);

        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.Purchase, 0m, Admin, "zero", unitCost: 1m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.Purchase, -1m, Admin, "negative", unitCost: 1m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.Purchase, 1.2345m, Admin, "too precise", unitCost: 1m));

        Assert.Equal(10m, cola.StockQuantity);
    }

    [Fact]
    public void A_purchase_needs_a_unit_cost()
    {
        var cola = Tracked("Cola", 20m, 10, 12m);
        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.Purchase, 5, Admin, "no cost", unitCost: null));
        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.Purchase, 5, Admin, "negative cost", unitCost: -1m));
        Assert.Equal(10m, cola.StockQuantity);
    }
}

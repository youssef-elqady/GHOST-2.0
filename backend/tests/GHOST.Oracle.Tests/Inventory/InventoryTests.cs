using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Domain.Services;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Inventory;

/// <summary>
/// Inventory rules, category "Inventory": weighted average cost, stock never below zero on a sale, the level bands,
/// stocktake differences, whole-pound prices and barcodes.
/// </summary>
public sealed class InventoryTests
{
    [Fact]
    public void Average_cost_follows_the_oracle_over_30_purchases()
    {
        var random = new DeterministicRandom(808080);
        var product = TestWorld.Sellable("مياه", 5m, stock: 0);
        var quantity = 0m;
        var average = 0m;

        for (var i = 0; i < 30; i++)
        {
            var bought = random.Next(1, 50);
            var cost = random.Next(1, 30);
            product.ApplyMovement(StockMovementType.Purchase, bought, TestWorld.Admin, "توريد", unitCost: cost);
            average = InventoryRules.AverageCostAfterPurchase(quantity, average, bought, cost);
            quantity += bought;

            Assert.Equal(quantity, product.StockQuantity);
            Assert.Equal(average, product.AvgCost);
        }
    }

    [Fact]
    public void A_purchase_at_the_same_cost_does_not_move_the_average()
    {
        var product = TestWorld.Sellable("مياه", 5m, stock: 10, unitCost: 4m);
        Assert.Equal(4m, product.AvgCost);
        product.ApplyMovement(StockMovementType.Purchase, 10m, TestWorld.Admin, "توريد", unitCost: 4m);
        Assert.Equal(4m, product.AvgCost);
    }

    [Fact]
    public void Reversing_a_purchase_takes_the_goods_and_their_value_out_together()
    {
        var product = TestWorld.Sellable("مياه", 5m, stock: 10, unitCost: 4m);
        product.ApplyMovement(StockMovementType.Purchase, 10m, TestWorld.Admin, "توريد", unitCost: 8m);
        Assert.Equal(6m, product.AvgCost);

        product.ApplyMovement(StockMovementType.PurchaseReversal, 10m, TestWorld.Admin, "مرتجع", unitCost: 8m);
        Assert.Equal(10m, product.StockQuantity);
        Assert.Equal(InventoryRules.AverageCostAfterReversal(20m, 6m, 10m, 8m), product.AvgCost);
        Assert.Equal(4m, product.AvgCost);
    }

    [Fact]
    public void A_sale_may_take_the_last_unit_but_never_more()
    {
        var shift = TestWorld.OpenShift();
        var product = TestWorld.Sellable("كولا", 10m, stock: 3);

        product.ApplyMovement(StockMovementType.Sale, 3m, TestWorld.Staff, "بيع", shiftId: shift.Id);
        Assert.Equal(0m, product.StockQuantity);

        Assert.Throws<BusinessRuleValidationException>(() =>
            product.ApplyMovement(StockMovementType.Sale, 1m, TestWorld.Staff, "بيع", shiftId: shift.Id));
        Assert.Equal(0m, product.StockQuantity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(1.2345)]
    public void A_movement_quantity_must_be_positive_with_three_decimals(decimal quantity)
    {
        var product = TestWorld.Sellable("كولا", 10m, stock: 5);
        Assert.Throws<BusinessRuleValidationException>(() =>
            product.ApplyMovement(StockMovementType.Purchase, quantity, TestWorld.Admin, "توريد", unitCost: 1m));
    }

    [Fact]
    public void A_purchase_needs_a_cost_and_refuses_a_negative_one()
    {
        var product = TestWorld.Sellable("كولا", 10m, stock: 5);
        Assert.Throws<BusinessRuleValidationException>(() =>
            product.ApplyMovement(StockMovementType.Purchase, 1m, TestWorld.Admin, "توريد"));
        Assert.Throws<BusinessRuleValidationException>(() =>
            product.ApplyMovement(StockMovementType.Purchase, 1m, TestWorld.Admin, "توريد", unitCost: -1m));
    }

    [Theory]
    [InlineData(9.999, 10, 30, StockBand.Critical)]
    [InlineData(10, 10, 30, StockBand.Low)]
    [InlineData(30, 10, 30, StockBand.Low)]
    [InlineData(30.001, 10, 30, StockBand.Good)]
    public void Stock_bands_follow_below_the_minimum_and_up_to_the_warning(decimal quantity, decimal min, decimal warning, StockBand band)
    {
        Assert.Equal(band, InventoryRules.Band(quantity, min, warning, trackStock: true));
    }

    [Fact]
    public void A_product_that_does_not_track_stock_is_untracked_and_refuses_movements()
    {
        var service = TestWorld.Untracked("خدمة", 30m);
        Assert.Equal(GHOST.Domain.Entities.StockLevel.Untracked, service.StockLevel);
        Assert.Equal(StockBand.Untracked, InventoryRules.Band(0m, 10m, 30m, trackStock: false));
        Assert.Throws<BusinessRuleValidationException>(() =>
            service.ApplyMovement(StockMovementType.Purchase, 1m, TestWorld.Admin, "توريد", unitCost: 1m));
    }

    [Fact]
    public void A_stocktake_difference_moves_stock_in_both_directions_and_never_below_zero()
    {
        var product = TestWorld.Sellable("كولا", 10m, stock: 20);
        product.ApplyStocktakeAdjustment(5m, TestWorld.Admin, "زيادة في الجرد", Guid.NewGuid());
        Assert.Equal(25m, product.StockQuantity);
        product.ApplyStocktakeAdjustment(-5m, TestWorld.Admin, "نقص في الجرد", Guid.NewGuid());
        Assert.Equal(20m, product.StockQuantity);

        Assert.Throws<BusinessRuleValidationException>(() =>
            product.ApplyStocktakeAdjustment(-21m, TestWorld.Admin, "نقص", Guid.NewGuid()));
        Assert.Throws<BusinessRuleValidationException>(() =>
            product.ApplyStocktakeAdjustment(0m, TestWorld.Admin, "لا فرق", Guid.NewGuid()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.5)]
    public void A_sale_price_is_a_positive_whole_number_of_pounds(decimal price)
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Product.CreateActive("صنف", null, null, "فئة", "قطعة", price, TestWorld.Admin));
    }

    [Fact]
    public void A_disabled_product_cannot_be_priced_and_an_unpriced_one_cannot_be_enabled()
    {
        var product = Product.CreatePendingPricing("جديد", null, "فئة", "قطعة", TestWorld.Admin);
        Assert.Throws<BusinessRuleValidationException>(() => product.Enable());
        product.SetSalePrice(10m, TestWorld.Admin, null);
        Assert.True(product.IsSellable);
        product.Disable();
        Assert.Throws<BusinessRuleValidationException>(() => product.SetSalePrice(12m, TestWorld.Admin, null));
    }

    [Fact]
    public void Thresholds_must_satisfy_zero_up_to_the_warning_figure()
    {
        var product = TestWorld.Sellable("كولا", 10m, stock: 5);
        Assert.Throws<BusinessRuleValidationException>(() => product.SetStockThresholds(-1m, 30m));
        Assert.Throws<BusinessRuleValidationException>(() => product.SetStockThresholds(40m, 30m));
        product.SetStockThresholds(10m, 10m);
    }

    [Fact]
    public void A_special_price_takes_two_decimals_and_never_goes_negative()
    {
        var product = TestWorld.Sellable("كولا", 20m, stock: 5);
        Assert.Throws<BusinessRuleValidationException>(() => product.SetSpecialPrice(-1m));
        Assert.Throws<BusinessRuleValidationException>(() => product.SetSpecialPrice(10.555m));
        product.SetSpecialPrice(10.55m);
        Assert.Equal(10.55m, product.SpecialPrice);
        product.SetSpecialPrice(null);
        Assert.Null(product.SpecialPrice);
    }

    [Fact]
    public void Barcodes_carry_a_correct_check_digit()
    {
        var code = Ean13.FromSequence(1);
        Assert.Equal(13, code.Length);
        Assert.True(Ean13.IsValid(code));
        Assert.StartsWith(Ean13.InStorePrefix, code);
        Assert.False(Ean13.IsValid(code[..12] + ((code[12] - '0' + 1) % 10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Ean13.FromSequence(0));
        Assert.Throws<ArgumentException>(() => Ean13.CheckDigit("123"));
    }

    // Moved from KnownDefects (6 Dec 2026): fixed in the domain; every refusal now happens before anything moves.
    [Fact]
    public void Receiving_an_untracked_product_leaves_the_drawer_untouched()
    {
        var shift = TestWorld.OpenShift(200m);
        var service = TestWorld.Untracked("خدمة", 50m);

        Assert.Throws<BusinessRuleValidationException>(() =>
            StockReceipt.Receive(shift, TestWorld.Staff, "supplier", new[] { new StockReceipt.Line(service, 2m, 10m, null) }));

        // Nothing can be received for a product that does not track stock, yet 20 EGP left the drawer.
        Assert.Equal(200m, shift.ExpectedCash);
    }

    // Moved from KnownDefects (6 Dec 2026): fixed in the domain; every refusal now happens before anything moves.
    [Fact]
    public void Rejecting_a_cash_receipt_without_an_open_shift_leaves_stock_and_receipt_untouched()
    {
        var shift = TestWorld.OpenShift(200m);
        var cola = TestWorld.Sellable("كولا", 20m, stock: 0);
        var receipt = StockReceipt.Receive(shift, TestWorld.Staff, "supplier", new[] { new StockReceipt.Line(cola, 10m, 8m, null) });

        Assert.Throws<BusinessRuleValidationException>(() =>
            receipt.Reject(TestWorld.Admin, "wrong supplier", ReceiptRejectionOutcome.ReverseCash,
                new Dictionary<Guid, Product> { [cola.Id] = cola }, cashReturnShift: null, netLivePaymentsOnReceipt: 0m));

        // Refused for the missing shift, yet the goods already left stock while the receipt stays Approved:
        // a retry with a shift reverses them a second time.
        Assert.Equal(10m, cola.StockQuantity);
        Assert.Equal(StockReceiptStatus.Approved, receipt.Status);
    }
}

using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Financial;

/// <summary>
/// Financial rules at checkout, category "Financial": what the drawer receives, what leaves stock, and what the invoice
/// records, checked against the oracle arithmetic over many baskets instead of a few hand-picked ones.
/// </summary>
public sealed class CheckoutTests
{
    [Fact]
    public void Basket_total_drawer_and_stock_follow_the_oracle_for_150_baskets()
    {
        var random = new DeterministicRandom(424242);
        for (var i = 0; i < 150; i++)
        {
            var shift = TestWorld.OpenShift(random.Next(0, 500));
            var opening = shift.ExpectedCash;
            var products = new List<(Product Product, decimal Quantity)>();
            var expectedTotal = 0m;
            for (var line = 0; line < random.Next(1, 4); line++)
            {
                var price = random.Next(1, 120);
                var quantity = random.Next(1, 6);
                var product = TestWorld.Sellable($"صنف {line}", price, stock: 50, unitCost: 3);
                products.Add((product, quantity));
                expectedTotal += quantity * price;
            }

            var sale = TestWorld.Checkout(shift, products.ToArray());

            Assert.Equal(expectedTotal, sale.Total);
            Assert.Equal(opening + expectedTotal, shift.ExpectedCash);
            Assert.Equal(expectedTotal, sale.PaidTotal);
            Assert.Equal(SaleStatus.Paid, sale.Status);
            foreach (var (product, quantity) in products)
                Assert.Equal(50m - quantity, product.StockQuantity);
        }
    }

    [Fact]
    public void A_fractional_pound_total_is_refused_and_nothing_moves()
    {
        var shift = TestWorld.OpenShift(100m);
        var product = TestWorld.Sellable("عصير", 5m, stock: 10);

        var error = Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1",
                new[] { new Sale.ProductLine(product, 1.5m) }, null, null, null));

        Assert.Contains("whole number of EGP", error.Message);
        Assert.Equal(100m, shift.ExpectedCash);
        Assert.Equal(10m, product.StockQuantity);
        Assert.False(Money.IsWholeEgp(7.5m));
    }

    [Fact]
    public void An_invoice_needs_at_least_one_line_and_no_product_twice()
    {
        var shift = TestWorld.OpenShift();
        var product = TestWorld.Sellable("شيبسي", 10m, stock: 10);

        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", Array.Empty<Sale.ProductLine>(), null, null, null));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1",
                new[] { new Sale.ProductLine(product, 1), new Sale.ProductLine(product, 2) }, null, null, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.0001)]
    public void A_quantity_must_be_positive_with_at_most_three_decimals(decimal quantity)
    {
        var shift = TestWorld.OpenShift();
        var product = TestWorld.Sellable("بسكويت", 10m, stock: 10);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, quantity) }, null, null, null));
        Assert.Equal(10m, product.StockQuantity);
    }

    [Fact]
    public void A_sale_bigger_than_the_stock_is_refused_and_changes_nothing()
    {
        var shift = TestWorld.OpenShift(100m);
        var product = TestWorld.Sellable("كولا", 20m, stock: 2);

        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 3) }, null, null, null));

        Assert.Equal(2m, product.StockQuantity);
        Assert.Equal(100m, shift.ExpectedCash);
        Assert.True(InventoryRules.CanSell(2m, 2m));
        Assert.False(InventoryRules.CanSell(2m, 3m));
    }

    [Fact]
    public void A_product_without_a_price_cannot_be_sold()
    {
        var shift = TestWorld.OpenShift();
        var pending = Product.CreatePendingPricing("جديد", null, "مشروبات", "علبة", TestWorld.Admin);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(pending, 1) }, null, null, null));
    }

    [Fact]
    public void A_product_that_does_not_track_stock_sells_without_a_stock_movement()
    {
        var shift = TestWorld.OpenShift(50m);
        var service = TestWorld.Untracked("خدمة", 30m);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(service, 1) }, null, null, null);

        Assert.Equal(30m, sale.Total);
        Assert.Equal(80m, shift.ExpectedCash);
        Assert.Empty(service.Movements);
    }

    [Fact]
    public void A_made_drink_does_not_move_its_own_stock_row()
    {
        var shift = TestWorld.OpenShift(0m);
        var drink = TestWorld.Sellable("كابتشينو", 30m, stock: 0);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1",
            new[] { new Sale.ProductLine(drink, 1, RecipeUnitCost: 4.25m, IsMade: true) }, null, null, null);

        Assert.Equal(30m, sale.Total);
        Assert.Equal(0m, drink.StockQuantity);
        Assert.Equal(4.25m, sale.Items.Single().UnitCostSnapshot);
    }

    [Fact]
    public void Paying_more_than_the_total_only_puts_the_total_in_the_drawer()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("شاي", 15m, stock: 5);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, amountReceived: 50m);

        Assert.Equal(30m, sale.Total);
        Assert.Equal(30m, sale.PaidTotal);
        Assert.Equal(30m, shift.ExpectedCash);
        Assert.Equal(0m, sale.DebtAmount);
    }

    [Fact]
    public void A_partial_payment_records_the_rest_as_a_debt_and_only_the_cash_in_the_drawer()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 25m, stock: 10);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: true);

        Assert.Equal(50m, sale.Total);
        Assert.Equal(30m, sale.PaidTotal);
        Assert.Equal(20m, sale.DebtAmount);
        Assert.Equal(20m, sale.DebtRemaining);
        Assert.Equal(30m, shift.ExpectedCash);
        Assert.Equal(sale.Total, sale.PaidTotal + sale.DebtAmount);
        Assert.Equal(DebtRules.Remaining(sale.DebtAmount, sale.DebtPaid), sale.DebtRemaining);
    }

    [Fact]
    public void A_short_payment_without_the_debt_choice_is_refused_before_stock_or_cash_moves()
    {
        var shift = TestWorld.OpenShift(100m);
        var product = TestWorld.Sellable("كولا", 25m, stock: 10);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
                null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: false));

        Assert.Equal(100m, shift.ExpectedCash);
        Assert.Equal(10m, product.StockQuantity);
    }

    [Fact]
    public void A_debt_payment_cannot_be_more_than_what_is_left()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 25m, stock: 10);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: true);

        Assert.Throws<BusinessRuleValidationException>(() => sale.ApplyDebtPayment(20.01m));
        sale.ApplyDebtPayment(20m);
        Assert.Equal(0m, sale.DebtRemaining);
        Assert.Throws<BusinessRuleValidationException>(() => sale.ApplyDebtPayment(1m));
    }

    [Fact]
    public void A_refunded_invoice_refuses_further_debt_payments()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 25m, stock: 10);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: true);
        var products = new Dictionary<Guid, Product> { [product.Id] = product };
        sale.RefundAll(TestWorld.Admin, "العميل غيّر رأيه", returnToStock: false, shift, products);

        Assert.Throws<BusinessRuleValidationException>(() => sale.ApplyDebtPayment(5m));
    }

    [Fact]
    public void Payments_always_add_up_to_what_was_collected()
    {
        var shift = TestWorld.OpenShift(10m);
        var product = TestWorld.Sellable("عصير", 18m, stock: 20);
        var sale = TestWorld.Checkout(shift, (product, 3));
        Assert.Equal(sale.PaidTotal, sale.Payments.Sum(p => p.Amount));
        Assert.Equal(sale.Items.Sum(i => i.LineTotal), sale.Subtotal);
        Assert.Equal(sale.Subtotal - sale.DiscountAmount, sale.Total);
    }

    // Moved from KnownDefects (6 Dec 2026): fixed in the domain; every refusal now happens before anything moves.
    [Fact]
    public void Checkout_with_a_short_payment_and_no_customer_name_leaves_stock_and_cash_untouched()
    {
        var shift = TestWorld.OpenShift(100m);
        var cola = TestWorld.Sellable("كولا", 25m, stock: 10);

        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) },
                null, null, null, amountReceived: 30m, debtCustomerName: "  ", allowDebt: true));

        // Refused for a missing name, yet the two cans already left the shelf and no cash was recorded.
        Assert.Equal(10m, cola.StockQuantity);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    // Moved from KnownDefects (6 Dec 2026): fixed in the domain; every refusal now happens before anything moves.
    [Fact]
    public void A_negative_debt_payment_is_refused_and_the_debt_is_unchanged()
    {
        var shift = TestWorld.OpenShift(0m);
        var cola = TestWorld.Sellable("كولا", 25m, stock: 10);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: true);

        Assert.Equal(20m, sale.DebtRemaining);
        Assert.Throws<BusinessRuleValidationException>(() => sale.ApplyDebtPayment(-5m));
        Assert.Equal(20m, sale.DebtRemaining);
    }
}

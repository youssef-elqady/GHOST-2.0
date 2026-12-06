using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Invoice;

/// <summary>
/// Invoice rules, category "Invoice": the arithmetic of the document itself (subtotal, discount, total, paid, debt),
/// the whole-pound rule, the gaming line taken from a completed session, and printing as a copy after the first time.
/// </summary>
[Collection("GhostClock")]
public sealed class InvoiceTests
{
    private static GHOST.Domain.Entities.Session CompletedSession(decimal rate, int minutes, Guid shiftId)
    {
        // The session really happened in the past: started `minutes` ago and closed at its own time limit.
        using var clock = ClockScope.MinutesAgo(minutes + 30);
        var session = new GHOST.Domain.Entities.Session(shiftId, Guid.NewGuid(), PlayType.Single, rate, minutes);
        session.CloseAtTimeLimit(shiftId, session.StartedAt.AddMinutes(minutes));
        return session;
    }

    [Fact]
    public void A_product_invoice_keeps_subtotal_total_and_paid_in_one_line()
    {
        var shift = TestWorld.OpenShift(0m);
        var cola = TestWorld.Sellable("كولا", 15m, stock: 10);
        var chips = TestWorld.Sellable("شيبسي", 10m, stock: 10);

        var sale = TestWorld.Checkout(shift, (cola, 2), (chips, 3));

        Assert.Equal(60m, sale.Subtotal);
        Assert.Equal(0m, sale.DiscountAmount);
        Assert.Equal(60m, sale.Total);
        Assert.Equal(60m, sale.PaidTotal);
        Assert.Equal(2, sale.Items.Count);
        Assert.All(sale.Items, item => Assert.Equal(item.Quantity * item.UnitPrice, item.LineTotal));
    }

    [Fact]
    public void A_gaming_line_takes_the_amount_of_a_completed_session()
    {
        var shift = TestWorld.OpenShift(0m);
        var session = CompletedSession(rate: 40m, minutes: 90, shift.Id);

        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", Array.Empty<Sale.ProductLine>(),
            new Sale.GamingLine(session, "لعب 90 دقيقة"), null, null);

        var expected = SessionBillingRules.Total(new[] { new BillingSegment(TimeSpan.FromMinutes(90), 40m) });
        Assert.Equal(expected, sale.Total);
        Assert.Equal(sale.SessionId, session.Id);
        Assert.Equal(SaleItemType.Gaming, sale.Items.Single().ItemType);
        Assert.Equal(expected, shift.ExpectedCash);
    }

    [Fact]
    public void A_running_or_cancelled_session_cannot_be_invoiced()
    {
        var shift = TestWorld.OpenShift();
        var running = new GHOST.Domain.Entities.Session(shift.Id, Guid.NewGuid(), PlayType.Single, 40m);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", Array.Empty<Sale.ProductLine>(),
                new Sale.GamingLine(running, "لعب"), null, null));

        var cancelled = new GHOST.Domain.Entities.Session(shift.Id, Guid.NewGuid(), PlayType.Single, 40m);
        cancelled.CancelSession(shift.Id, "خطأ");
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-2", Array.Empty<Sale.ProductLine>(),
                new Sale.GamingLine(cancelled, "لعب"), null, null));
    }

    [Fact]
    public void Session_and_products_on_one_invoice_add_up()
    {
        var shift = TestWorld.OpenShift(0m);
        var session = CompletedSession(rate: 60m, minutes: 30, shift.Id);   // 30
        var cola = TestWorld.Sellable("كولا", 20m, stock: 10);              // 2 x 20 = 40

        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1",
            new[] { new Sale.ProductLine(cola, 2) }, new Sale.GamingLine(session, "لعب"), null, null);

        Assert.Equal(70m, sale.Subtotal);
        Assert.Equal(70m, sale.Total);
        Assert.Equal(70m, shift.ExpectedCash);
    }

    [Fact]
    public void A_whole_pound_invoice_stays_whole_for_every_whole_price_and_quantity()
    {
        var random = new DeterministicRandom(919191);
        for (var i = 0; i < 100; i++)
        {
            var shift = TestWorld.OpenShift(0m);
            var price = random.Next(1, 500);
            var quantity = random.Next(1, 20);
            var product = TestWorld.Sellable("صنف", price, stock: 100);
            var sale = TestWorld.Checkout(shift, (product, quantity));
            Assert.True(Money.IsWholeEgp(sale.Total));
            Assert.Equal((decimal)(price * quantity), sale.Total);
        }
    }

    [Fact]
    public void A_discount_is_recorded_on_the_invoice_and_taken_off_the_total()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("وجبة", 100m, stock: 10);
        var discount = new Sale.DiscountInput(DiscountType.Percent, 10m, "عميل دائم", TestWorld.Admin,
            DiscountRules.DefaultMaxProductPercent, DiscountRules.DefaultMaxGamingPercent);

        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 1) },
            null, discount, null);

        Assert.Equal(10m, sale.DiscountAmount);
        Assert.Equal(90m, sale.Total);
        Assert.Equal(DiscountType.Percent, sale.DiscountType);
        Assert.Equal("عميل دائم", sale.DiscountReason);
        Assert.Equal(TestWorld.Admin, sale.DiscountApprovedById);
        Assert.Equal(sale.Subtotal - sale.DiscountAmount, sale.Total);
    }

    [Fact]
    public void An_invoice_number_is_required()
    {
        var shift = TestWorld.OpenShift();
        var product = TestWorld.Sellable("كولا", 10m, stock: 5);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, " ", new[] { new Sale.ProductLine(product, 1) }, null, null, null));
    }

    [Fact]
    public void The_first_print_is_the_original_and_every_later_one_is_a_copy()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 10m, stock: 5);
        var sale = TestWorld.Checkout(shift, (product, 1));

        Assert.False(sale.RegisterPrint());
        Assert.True(sale.RegisterPrint());
        Assert.True(sale.RegisterPrint());
        Assert.Equal(3, sale.PrintCount);
    }

    [Fact]
    public void A_refunded_invoice_can_still_be_printed_as_a_copy()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 10m, stock: 5);
        var sale = TestWorld.Checkout(shift, (product, 1));
        sale.RefundAll(TestWorld.Admin, "خطأ في الطلب", returnToStock: false, shift,
            new Dictionary<Guid, Product> { [product.Id] = product });

        Assert.False(sale.RegisterPrint());   // first print of the refunded invoice is still the original
        Assert.True(sale.RegisterPrint());    // and after that, copies
    }

    [Fact]
    public void A_special_price_never_charges_more_than_the_shelf_price()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 20m, stock: 10);
        product.SetSpecialPrice(25m); // a price cut left the special price above the shelf price

        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 1) },
            null, null, null, customerId: TestWorld.Staff, specialPrice: true);

        Assert.Equal(20m, sale.Items.Single().UnitPrice);
        Assert.Null(sale.Items.Single().NormalUnitPrice);
    }

    [Fact]
    public void A_special_price_below_the_shelf_price_records_the_difference()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 20m, stock: 10);
        product.SetSpecialPrice(15m);

        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, customerId: TestWorld.Staff, specialPrice: true);

        Assert.Equal(30m, sale.Total);
        Assert.True(sale.IsSpecialPrice);
        Assert.Equal(10m, sale.SpecialPriceDifference);
        Assert.Equal(20m, sale.Items.Single().NormalUnitPrice);
    }
}

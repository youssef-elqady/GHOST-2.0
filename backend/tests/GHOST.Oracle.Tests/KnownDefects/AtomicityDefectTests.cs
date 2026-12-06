using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.KnownDefects;

/// <summary>
/// Defects this suite found. Each test states the rule the owner approved and shows the application breaking it, so the
/// expectation is NOT adjusted to the current behaviour: the fix belongs in the product code.
///
/// They are all the same shape: a domain method changes stock or cash and only then finds the reason to refuse, so the
/// aggregate is left half-moved. Today the API paths mask it (checkout and stock intake run in an explicit transaction;
/// the refusal audit writes in its own scope and saves nothing from the failed request), which is exactly why it has not
/// been seen in a venue yet. Any caller that saves after a refusal - the simulation runner, a future handler, a retry in
/// the same request - would persist half a sale or half a refund.
///
/// Run them with: dotnet test --filter "Category=KnownDefect"
/// </summary>
[Trait("Category", "KnownDefect")]
public sealed class AtomicityDefectTests
{
    [Fact]
    public void Checkout_with_a_short_payment_and_no_customer_name_leaves_stock_deducted()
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

    [Fact]
    public void Refund_when_the_drawer_cannot_cover_it_leaves_stock_restored()
    {
        var shift = TestWorld.OpenShift(0m);
        var cola = TestWorld.Sellable("كولا", 20m, stock: 10);
        var sale = TestWorld.Checkout(shift, (cola, 5m));
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 95m, TestWorld.Staff, "rent");

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, "customer changed his mind", returnToStock: true, shift,
                new Dictionary<Guid, Product> { [cola.Id] = cola }));

        // The refund was refused (drawer holds 5, refund is 100) but the five cans are back: a retry restores them twice.
        Assert.Equal(5m, cola.StockQuantity);
        Assert.Equal(SaleStatus.Paid, sale.Status);
    }

    [Fact]
    public void Rejecting_a_cash_receipt_without_an_open_shift_reverses_the_stock_anyway()
    {
        var shift = TestWorld.OpenShift(200m);
        var cola = TestWorld.Sellable("كولا", 20m, stock: 0);
        var receipt = StockReceipt.Receive(shift, TestWorld.Staff, "supplier", new[] { new StockReceipt.Line(cola, 10m, 8m, null) });

        Assert.Throws<BusinessRuleValidationException>(() =>
            receipt.Reject(TestWorld.Admin, "wrong supplier", ReceiptRejectionOutcome.ReverseCash,
                new Dictionary<Guid, Product> { [cola.Id] = cola }, cashReturnShift: null));

        // Refused for the missing shift, yet the goods already left stock while the receipt stays Approved:
        // a retry with a shift reverses them a second time.
        Assert.Equal(10m, cola.StockQuantity);
        Assert.Equal(StockReceiptStatus.Approved, receipt.Status);
    }

    [Fact]
    public void Receiving_an_untracked_product_takes_the_cash_out_before_refusing()
    {
        var shift = TestWorld.OpenShift(200m);
        var service = TestWorld.Untracked("خدمة", 50m);

        Assert.Throws<BusinessRuleValidationException>(() =>
            StockReceipt.Receive(shift, TestWorld.Staff, "supplier", new[] { new StockReceipt.Line(service, 2m, 10m, null) }));

        // Nothing can be received for a product that does not track stock, yet 20 EGP left the drawer.
        Assert.Equal(200m, shift.ExpectedCash);
    }

    [Fact]
    public void A_negative_debt_payment_is_accepted_and_increases_the_debt()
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

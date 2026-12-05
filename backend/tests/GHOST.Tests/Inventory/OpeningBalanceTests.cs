using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Opening balance (owner's rule, 6 Dec 2026): goods already on the shelf when the venue starts using GHOST enter with
/// their quantity and their real cost, and never invent a supplier debt or take money out of the drawer. Without it the
/// only honest starting point is zero stock, and the seeded products cannot be sold until a delivery arrives.
/// </summary>
public sealed class OpeningBalanceTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void AnOpeningBalanceRaisesStockAndItsRealCost_AndMovesNoMoney()
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Staff, 500m);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);

        var receipt = StockReceipt.Receive(shift, Staff, null, new[] { new StockReceipt.Line(cola, 48, 9m, null) },
            paymentTerms: StockReceiptPaymentTerms.Opening);

        Assert.Equal(StockReceiptPaymentTerms.Opening, receipt.PaymentTerms);
        Assert.Equal(48m, cola.StockQuantity);
        Assert.Equal(9m, cola.AvgCost);
        Assert.Equal(432m, receipt.TotalCost);
        // The drawer is untouched: nothing was paid at the moment of the count.
        Assert.Equal(500m, shift.ExpectedCash);
    }

    [Fact]
    public void AnOpeningBalanceNeedsARealCostPerUnit()
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Staff, 500m);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);

        var error = Assert.Throws<BusinessRuleValidationException>(() =>
            StockReceipt.Receive(shift, Staff, null, new[] { new StockReceipt.Line(cola, 48, 0m, null) },
                paymentTerms: StockReceiptPaymentTerms.Opening));

        Assert.StartsWith("An opening balance needs a real cost per unit", error.Message);
        Assert.Equal(0m, cola.StockQuantity);
    }

    [Fact]
    public void AnOpeningBalanceIsNeverAPayable()
    {
        // Supplier balances and the money ledger count only credit receipts, so an opening count can never read as owed.
        var shift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Staff, 500m);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);

        var receipt = StockReceipt.Receive(shift, Staff, "مصطفى", new[] { new StockReceipt.Line(cola, 10, 12m, null) },
            paymentTerms: StockReceiptPaymentTerms.Opening);

        Assert.NotEqual(StockReceiptPaymentTerms.OnCredit, receipt.PaymentTerms);
        Assert.Equal(500m, shift.ExpectedCash);
        Assert.Equal(10m, cola.StockQuantity);
    }
}

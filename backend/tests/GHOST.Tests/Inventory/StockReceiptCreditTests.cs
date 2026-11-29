using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

public sealed class StockReceiptCreditTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void OnCreditReceipt_RaisesStock_ButLeavesTheDrawerAlone()
    {
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Staff, 500m);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);

        var receipt = StockReceipt.Receive(shift, Staff, "مصطفى", new[] { new StockReceipt.Line(cola, 10, 12m, null) },
            paymentTerms: StockReceiptPaymentTerms.OnCredit);

        Assert.Equal(StockReceiptPaymentTerms.OnCredit, receipt.PaymentTerms);
        Assert.Equal(120m, receipt.TotalCost);
        Assert.Equal(10m, cola.StockQuantity);
        Assert.Equal(500m, shift.ExpectedCash);
    }

    [Fact]
    public void CashReceipt_IsTheDefaultAndStillTakesTheMoney()
    {
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Staff, 500m);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);

        var receipt = StockReceipt.Receive(shift, Staff, "مصطفى", new[] { new StockReceipt.Line(cola, 10, 12m, null) });

        Assert.Equal(StockReceiptPaymentTerms.PaidInCash, receipt.PaymentTerms);
        Assert.Equal(380m, shift.ExpectedCash);
    }
}

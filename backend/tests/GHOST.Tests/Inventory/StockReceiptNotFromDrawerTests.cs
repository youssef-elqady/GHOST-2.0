using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

public sealed class StockReceiptNotFromDrawerTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static (Shift shift, Product cola) Setup(decimal opening)
        => (new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Staff, opening),
            Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin));

    [Fact]
    public void StaffReceipt_RaisesStock_AndLeavesTheDrawerUntouched()
    {
        var (shift, cola) = Setup(500m);

        var receipt = StockReceipt.Receive(shift, Staff, "مصطفى", new[] { new StockReceipt.Line(cola, 10, 12m, null) },
            paymentTerms: StockReceiptPaymentTerms.NotFromDrawer);

        Assert.Equal(120m, receipt.TotalCost);
        Assert.Equal(10m, cola.StockQuantity);
        Assert.Equal(500m, shift.ExpectedCash);
        Assert.DoesNotContain(shift.CashTransactions, c => c.Type == CashTransactionType.StockPurchase);
    }

    [Fact]
    public void StaffReceipt_IsNotBlockedWhenTheDrawerIsEmpty()
    {
        var (shift, cola) = Setup(0m);

        var receipt = StockReceipt.Receive(shift, Staff, null, new[] { new StockReceipt.Line(cola, 5, 30m, null) },
            paymentTerms: StockReceiptPaymentTerms.NotFromDrawer);

        Assert.Equal(150m, receipt.TotalCost);
        Assert.Equal(5m, cola.StockQuantity);
        Assert.Equal(0m, shift.ExpectedCash);
    }

    [Fact]
    public void CashReceipt_WithAnEmptyDrawer_StillFails_ForTheAdminPath()
    {
        var (shift, cola) = Setup(0m);

        Assert.ThrowsAny<Exception>(() => StockReceipt.Receive(shift, Admin, null,
            new[] { new StockReceipt.Line(cola, 5, 30m, null) }));
    }

    [Fact]
    public void RejectWithReverseCash_GivesNothingBack_WhenTheReceiptNeverTookCash()
    {
        var (shift, cola) = Setup(500m);
        var receipt = StockReceipt.Receive(shift, Staff, null, new[] { new StockReceipt.Line(cola, 10, 12m, null) },
            paymentTerms: StockReceiptPaymentTerms.NotFromDrawer);

        receipt.Reject(Admin, "خطأ", ReceiptRejectionOutcome.ReverseCash,
            new Dictionary<Guid, Product> { [cola.Id] = cola }, shift);

        Assert.Equal(StockReceiptStatus.Rejected, receipt.Status);
        Assert.Equal(0m, cola.StockQuantity);
        Assert.Equal(500m, shift.ExpectedCash);
    }

    [Fact]
    public void RejectWithReverseCash_StillReturnsTheMoney_ForACashReceipt()
    {
        var (shift, cola) = Setup(500m);
        var receipt = StockReceipt.Receive(shift, Staff, null, new[] { new StockReceipt.Line(cola, 10, 12m, null) });
        Assert.Equal(380m, shift.ExpectedCash);

        receipt.Reject(Admin, "خطأ", ReceiptRejectionOutcome.ReverseCash,
            new Dictionary<Guid, Product> { [cola.Id] = cola }, shift);

        Assert.Equal(500m, shift.ExpectedCash);
    }
}

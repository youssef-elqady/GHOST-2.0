using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Inventory;

/// <summary>The owner's rule: a stock receipt is recorded as it happens, no admin approval step.
/// The admin still sees everything that was supplied and can reverse a wrong receipt.</summary>
public sealed class StockReceiptAutoApproveTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static Shift OpenShift(decimal opening)
        => new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, opening);

    private static Product Prod(string name = "Tea") => Product.CreateActive(name, null, null, "Hot", "bag", 10m, Admin);

    private static StockReceipt.Line Line(Product p, decimal qty, decimal cost) => new(p, qty, cost, null);

    [Fact]
    public void Receive_IsApprovedImmediately_AndStillRaisesStockAndTakesCash()
    {
        var shift = OpenShift(500m);
        var tea = Prod();

        var receipt = StockReceipt.Receive(shift, Staff, "Supplier", new[] { Line(tea, 10, 12m) });

        Assert.Equal(StockReceiptStatus.Approved, receipt.Status);
        Assert.Null(receipt.DecidedById);
        Assert.Equal(10m, tea.StockQuantity);
        Assert.Equal(380m, shift.ExpectedCash);
    }

    [Fact]
    public void Reverse_ApprovedReceipt_ReturnsStockAndCash()
    {
        var shift = OpenShift(500m);
        var tea = Prod();
        var receipt = StockReceipt.Receive(shift, Staff, "Supplier", new[] { Line(tea, 10, 12m) });

        receipt.Reject(Admin, "wrong quantity", ReceiptRejectionOutcome.ReverseCash,
            new Dictionary<Guid, Product> { [tea.Id] = tea }, shift, 0m);

        Assert.Equal(StockReceiptStatus.Rejected, receipt.Status);
        Assert.Equal(0m, tea.StockQuantity);
        Assert.Equal(500m, shift.ExpectedCash);
    }

    [Fact]
    public void Approve_OnAnAlreadyApprovedReceipt_IsRefused()
    {
        var shift = OpenShift(500m);
        var tea = Prod();
        var receipt = StockReceipt.Receive(shift, Staff, "Supplier", new[] { Line(tea, 5, 10m) });

        Assert.Throws<BusinessRuleValidationException>(() => receipt.Approve(Admin));
    }
}

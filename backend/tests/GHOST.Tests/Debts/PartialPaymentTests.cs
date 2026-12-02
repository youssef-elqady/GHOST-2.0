using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Debts;

/// <summary>Defect 1: a received amount below the total completes the sale, the drawer holds only the cash received, the rest is a named debt.</summary>
public sealed class PartialPaymentTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static (Shift shift, Product cola) Setup()
    {
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Staff, 100m);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "رصيد", unitCost: 5m);
        return (shift, cola);
    }

    private static Sale Sell(Shift shift, Product cola, decimal qty, decimal? received, string? customer)
        => Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, qty) }, null, null, "k" + Guid.NewGuid(), received, customer, allowDebt: true);

    [Fact]
    public void ShortPayment_WithoutTheDebtChoice_IsRefused_WithTheRemainingAmount_AndNothingMoves()
    {
        var (shift, cola) = Setup();
        var lines = new[] { new Sale.ProductLine(cola, 2m) }; // total 40
        var ex = Assert.Throws<GHOST.Domain.Exceptions.BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", lines, null, null, "k-short", 30m, "أحمد"));
        Assert.Equal("Received amount is less than the invoice total. Remaining: 10", ex.Message);
        // Same refusal when no customer is named, and for a zero amount.
        Assert.Throws<GHOST.Domain.Exceptions.BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-2", lines, null, null, "k-short2", 0m, null));
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public void ShortPayment_WithTheDebtChoice_PaysWhatCameInAndRecordsTheRest()
    {
        var (shift, cola) = Setup();
        var sale = Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2m) }, null, null, "k-debt", 30m, "أحمد", allowDebt: true);
        Assert.Equal(30m, sale.PaidTotal);
        Assert.Equal(10m, sale.DebtAmount);
        Assert.Equal(130m, shift.ExpectedCash);
    }

    [Fact]
    public void FullAndOverPayment_AreUnaffected_ByTheDebtChoice()
    {
        var (shift, cola) = Setup();
        var full = Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2m) }, null, null, "k1", 40m, null);
        var over = Sale.CheckoutCash(shift, Staff, "GS-2", new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k2", 100m, null);
        var flagged = Sale.CheckoutCash(shift, Staff, "GS-3", new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k3", 20m, null, allowDebt: true);
        Assert.Equal(0m, full.DebtAmount); Assert.Equal(0m, over.DebtAmount); Assert.Equal(0m, flagged.DebtAmount);
    }

    [Fact]
    public void EmptyReceived_IsAFullPayment_AsBefore()
    {
        var (shift, cola) = Setup();
        var sale = Sell(shift, cola, 2m, null, null);
        Assert.Equal(40m, sale.PaidTotal);
        Assert.Equal(0m, sale.DebtAmount);
        Assert.Equal(140m, shift.ExpectedCash);
    }

    [Fact]
    public void ReceivedAboveTheTotal_IsAFullPayment_NoDebt()
    {
        var (shift, cola) = Setup();
        var sale = Sell(shift, cola, 2m, 100m, null);
        Assert.Equal(40m, sale.PaidTotal);
        Assert.Equal(0m, sale.DebtAmount);
        Assert.Equal(140m, shift.ExpectedCash);
    }

    [Fact]
    public void LessThanTheTotal_CompletesTheSale_DrawerGetsOnlyTheCash_RestIsDebt()
    {
        var (shift, cola) = Setup();
        var sale = Sell(shift, cola, 2m, 25m, "  أحمد  ");
        Assert.Equal(SaleStatus.Paid, sale.Status);
        Assert.Equal(40m, sale.Total);
        Assert.Equal(25m, sale.PaidTotal);
        Assert.Equal(15m, sale.DebtAmount);
        Assert.Equal("أحمد", sale.DebtCustomerName);
        Assert.Equal(125m, shift.ExpectedCash);   // 100 opening + 25 received, not 140
        Assert.Equal(8m, cola.StockQuantity);       // the goods did leave
    }

    [Fact]
    public void NothingReceived_PutsNoCashInTheDrawer_AndTheWholeTotalIsDebt()
    {
        var (shift, cola) = Setup();
        var sale = Sell(shift, cola, 2m, 0m, "سلمى");
        Assert.Equal(0m, sale.PaidTotal);
        Assert.Equal(40m, sale.DebtAmount);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ADebtNeedsACustomerName_AndNothingIsChanged(string? name)
    {
        var (shift, cola) = Setup();
        Assert.Throws<BusinessRuleValidationException>(() => Sell(shift, cola, 2m, 10m, name));
    }

    [Fact]
    public void NegativeReceived_IsRefused()
    {
        var (shift, cola) = Setup();
        Assert.Throws<BusinessRuleValidationException>(() => Sell(shift, cola, 2m, -1m, "أحمد"));
    }

    [Fact]
    public void RefundingAPartlyPaidInvoice_ReturnsOnlyTheCashThatCameIn()
    {
        var (shift, cola) = Setup();
        var sale = Sell(shift, cola, 2m, 25m, "أحمد");
        sale.RefundAll(Admin, "خطأ", true, shift, new Dictionary<Guid, Product> { [cola.Id] = cola });
        Assert.Equal(100m, shift.ExpectedCash);
    }
}

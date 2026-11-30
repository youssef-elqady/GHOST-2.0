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
        => Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, qty) }, null, null, "k" + Guid.NewGuid(), received, customer);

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

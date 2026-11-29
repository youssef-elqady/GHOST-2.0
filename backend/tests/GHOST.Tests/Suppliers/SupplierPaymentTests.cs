using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Suppliers;

public sealed class SupplierPaymentTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void Record_KeepsTheAmountAndSupplier()
    {
        var payment = SupplierPayment.Record("مصطفى حسنين", 120.456m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin);

        Assert.Equal("مصطفى حسنين", payment.SupplierName);
        Assert.Equal(120.46m, payment.Amount);
        Assert.False(payment.IsReversal);
    }

    [Fact]
    public void Record_RejectsAnEmptySupplier()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            SupplierPayment.Record("  ", 10m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin));

    [Fact]
    public void Record_RejectsANonPositiveAmount()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            SupplierPayment.Record("مصطفى", 0m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin));

    [Fact]
    public void Record_RequiresAShiftForDrawerMoney()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            SupplierPayment.Record("مصطفى", 10m, DateTimeOffset.UtcNow, MoneySource.Drawer, Admin));

    [Fact]
    public void Reverse_PointsAtTheOriginalAndCancelsItExactly()
    {
        var original = SupplierPayment.Record("مصطفى", 75m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin);
        var reversal = SupplierPayment.Reverse(original, Admin, "خطأ في المبلغ");

        Assert.Equal(original.Id, reversal.ReversalOfId);
        Assert.Equal(original.Amount, reversal.Amount);
        Assert.Equal(original.SupplierName, reversal.SupplierName);
        Assert.True(reversal.IsReversal);
    }

    [Fact]
    public void Reverse_RefusesToReverseAReversal()
    {
        var original = SupplierPayment.Record("مصطفى", 75m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin);
        var reversal = SupplierPayment.Reverse(original, Admin);

        Assert.Throws<BusinessRuleValidationException>(() => SupplierPayment.Reverse(reversal, Admin));
    }
}

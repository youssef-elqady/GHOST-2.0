using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Consumption;

public sealed class StaffConsumptionTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static Product Cola(decimal salePrice = 20m)
        => Product.CreateActive("كولا", null, null, "مشروبات", "علبة", salePrice, Admin);

    [Fact]
    public void StaffPrice_OverridesTheSalePrice_WhenSet()
    {
        var cola = Cola();
        cola.SetStaffPrice(12.5m, Admin);

        Assert.Equal(12.5m, cola.StaffPrice);
    }

    [Fact]
    public void StaffPrice_RejectsANegativeValue()
    {
        var cola = Cola();
        Assert.Throws<BusinessRuleValidationException>(() => cola.SetStaffPrice(-1m, Admin));
    }

    [Fact]
    public void Consumption_ChargesTheStaffPrice_AndDropsStock()
    {
        var cola = Cola();
        cola.SetStaffPrice(12m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "Purchase", unitCost: 8m);

        var entry = StaffConsumption.Record(Staff, cola.Id, 2m, cola.StaffPrice!.Value, cola.AvgCost, DateTimeOffset.UtcNow, Staff);
        cola.ApplyMovement(StockMovementType.StaffConsumption, 2m, Staff, "Staff consumption", sourceType: nameof(StaffConsumption), sourceId: entry.Id);

        Assert.Equal(24m, entry.Amount);
        Assert.Equal(16m, entry.Cost);
        Assert.Equal(8m, cola.StockQuantity);
    }

    [Fact]
    public void Consumption_FallsBackToTheSalePrice_WhenNoStaffPriceIsSet()
    {
        var cola = Cola(20m);
        var entry = StaffConsumption.Record(Staff, cola.Id, 1m, cola.StaffPrice ?? cola.SalePrice, cola.AvgCost, DateTimeOffset.UtcNow, Staff);

        Assert.Equal(20m, entry.Amount);
    }

    [Fact]
    public void Consumption_CannotExceedStock()
    {
        var cola = Cola();
        cola.ApplyMovement(StockMovementType.Purchase, 1m, Admin, "Purchase", unitCost: 8m);

        Assert.Throws<BusinessRuleValidationException>(() =>
            cola.ApplyMovement(StockMovementType.StaffConsumption, 2m, Staff, "Staff consumption"));
    }

    [Fact]
    public void Reverse_CancelsTheSameAmount()
    {
        var cola = Cola();
        var entry = StaffConsumption.Record(Staff, cola.Id, 1m, 12m, 8m, DateTimeOffset.UtcNow, Staff);
        var reversal = StaffConsumption.Reverse(entry, Admin, "خطأ");

        Assert.Equal(entry.Id, reversal.ReversalOfId);
        Assert.Equal(entry.Amount, reversal.Amount);
        Assert.Throws<BusinessRuleValidationException>(() => StaffConsumption.Reverse(reversal, Admin));
    }
}

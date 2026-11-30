using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

/// <summary>Rejecting an approved purchase must take its cost out of the average, not leave the product priced by goods that never stayed.</summary>
public sealed class RejectRestoresAverageCostTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static Product Cola()
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        p.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "رصيد", unitCost: 10m);
        return p;
    }

    [Fact]
    public void Reversal_RestoresTheAverage()
    {
        var p = Cola();
        p.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "توريد", unitCost: 30m);
        Assert.Equal(20m, p.AvgCost);
        p.ApplyMovement(StockMovementType.PurchaseReversal, 10m, Admin, "رفض", unitCost: 30m);
        Assert.Equal(10m, p.AvgCost);
        Assert.Equal(10m, p.StockQuantity);
    }

    [Fact]
    public void Reversal_WhenTheNumbersNoLongerAddUp_LeavesTheAverageAlone()
    {
        var p = Cola();
        p.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "توريد", unitCost: 30m); // 20 @ 20
        p.ApplyMovement(StockMovementType.Sale, 5m, Admin, "بيع");                       // 15 @ 20
        p.ApplyMovement(StockMovementType.PurchaseReversal, 10m, Admin, "رفض", unitCost: 30m); // 5 left
        Assert.Equal(5m, p.StockQuantity);
        Assert.Equal(20m, p.AvgCost); // (15*20 - 10*30) is not positive: the average is left alone
    }

    [Fact]
    public void Reversal_ThatEmptiesTheStock_KeepsTheAverage()
    {
        var p = Cola();
        p.ApplyMovement(StockMovementType.PurchaseReversal, 10m, Admin, "رفض", unitCost: 10m);
        Assert.Equal(0m, p.StockQuantity);
        Assert.Equal(10m, p.AvgCost);
    }
}

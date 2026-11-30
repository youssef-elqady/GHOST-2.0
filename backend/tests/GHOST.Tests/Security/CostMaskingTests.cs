using GHOST.Application.Inventory;

namespace GHOST.Tests.Security;

public sealed class CostMaskingTests
{
    private static ProductDto Dto() => new(Guid.NewGuid(), "كولا", null, null, "مشروبات", "علبة", 20m, 7.5m, 10m, 1m, 2m, "Active", "Ok", true);

    [Fact]
    public void Staff_SeeZeroPurchaseCost() => Assert.Equal(0m, Dto().ForCaller(false).AvgCost);

    [Fact]
    public void Admin_SeesPurchaseCost() => Assert.Equal(7.5m, Dto().ForCaller(true).AvgCost);

    [Fact]
    public void Staff_SeeZeroMovementUnitCost()
    {
        var m = new StockMovementDto(Guid.NewGuid(), "Purchase", 5m, 4.25m, 15m, null, Guid.NewGuid(), "x", DateTimeOffset.UtcNow);
        Assert.Equal(0m, m.ForCaller(false).UnitCost);
        Assert.Equal(4.25m, m.ForCaller(true).UnitCost);
    }
}

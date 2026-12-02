using GHOST.Application.Inventory;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Inventory;

public sealed class ProductCreatorVisibilityTests
{
    [Fact]
    public void ProductDto_CarriesWhoAddedTheProductAndWhen()
    {
        var staff = Guid.NewGuid();
        var p = Product.CreatePendingPricing("Chips", null, "Snacks", "bag", staff);

        var dto = InventoryHandler.ToDto(p);

        Assert.Equal(staff, dto.CreatedById);
        Assert.Equal(p.CreatedAt, dto.CreatedAt);
    }

    [Fact]
    public void ProductDto_StaffViewStillHidesCost_AndKeepsCreator()
    {
        var staff = Guid.NewGuid();
        var dto = InventoryHandler.ToDto(Product.CreatePendingPricing("Chips", null, "Snacks", "bag", staff)).ForCaller(isAdmin: false);

        Assert.Equal(0m, dto.AvgCost);
        Assert.Equal(staff, dto.CreatedById);
    }
}

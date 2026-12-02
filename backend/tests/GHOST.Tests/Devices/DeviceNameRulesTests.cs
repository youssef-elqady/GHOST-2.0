using GHOST.Application.Devices;

namespace GHOST.Tests.Devices;

public sealed class DeviceNameRulesTests
{
    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void IsTaken_ComparesNamesAfterTheFoldRule()
    {
        var existing = new[] { (First, "صالة كبيرة") };

        Assert.True(DeviceNameRules.IsTaken("صاله كبيره", existing));
    }

    [Fact]
    public void IsTaken_IgnoresTheDeviceBeingRenamed()
    {
        var existing = new[] { (First, "PS5 1"), (Second, "PS5 2") };

        Assert.False(DeviceNameRules.IsTaken("PS5 1", existing, First));
        Assert.True(DeviceNameRules.IsTaken("PS5 2", existing, First));
    }

    [Fact]
    public void IsTaken_AllowsADifferentName()
    {
        var existing = new[] { (First, "PS5 1") };

        Assert.False(DeviceNameRules.IsTaken("PS5 9", existing));
    }
}

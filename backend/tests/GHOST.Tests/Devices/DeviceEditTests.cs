using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Devices;

public sealed class DeviceEditTests
{
    private static Device NewDevice()
    {
        var device = new Device("PS5 1", "PS5");
        device.SetRate(PlayType.Single, 25m);
        device.SetRate(PlayType.Multi, 40m);
        return device;
    }

    [Fact]
    public void Rename_TrimsAndStoresTheNewName()
    {
        var device = NewDevice();

        device.Rename("  PS5 - الصالة  ");

        Assert.Equal("PS5 - الصالة", device.Name);
        Assert.Equal(25m, device.GetRate(PlayType.Single));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rename_RejectsAnEmptyName(string name)
    {
        var device = NewDevice();

        var error = Assert.Throws<BusinessRuleValidationException>(() => device.Rename(name));

        Assert.Equal("Device name is required.", error.Message);
        Assert.Equal("PS5 1", device.Name);
    }

    [Fact]
    public void Rename_RejectsANameLongerThan100Characters()
    {
        var device = NewDevice();

        Assert.Throws<BusinessRuleValidationException>(() => device.Rename(new string('x', 101)));
        Assert.Equal("PS5 1", device.Name);
    }

    [Fact]
    public void EnsureNoOpenSession_RefusesWhileASessionIsOpen()
    {
        var device = NewDevice();

        var error = Assert.Throws<BusinessRuleValidationException>(() => device.EnsureNoOpenSession(true));

        Assert.Equal("This device is in an open session. End the session first, then try again.", error.Message);
    }

    [Fact]
    public void EnsureNoOpenSession_AllowsADeviceWithNoOpenSession()
    {
        var device = NewDevice();

        device.EnsureNoOpenSession(false);

        Assert.True(device.IsActive);
    }

    [Fact]
    public void EnsureCanBeDeleted_RefusesADeviceWithSessionHistory()
    {
        var device = NewDevice();

        var error = Assert.Throws<BusinessRuleValidationException>(() => device.EnsureCanBeDeleted(true));

        Assert.StartsWith("This device has recorded sessions", error.Message);
    }

    [Fact]
    public void EnsureCanBeDeleted_AllowsADeviceThatWasNeverUsed()
    {
        var device = NewDevice();

        device.EnsureCanBeDeleted(false);

        Assert.True(device.IsActive);
    }

    [Fact]
    public void Deactivate_RefusesWhileTheDeviceIsRunning()
    {
        var device = NewDevice();
        device.MarkAsRunning(PlayType.Single);

        var error = Assert.Throws<BusinessRuleValidationException>(() => device.Deactivate());

        Assert.Equal("A device with an active or reserved operation cannot be deactivated.", error.Message);
        Assert.True(device.IsActive);
    }

    [Fact]
    public void Deactivate_ThenReactivate_ReturnsTheDeviceToAvailable()
    {
        var device = NewDevice();

        device.Deactivate();
        Assert.False(device.IsActive);
        Assert.Equal(DeviceStatus.Offline, device.Status);

        device.Reactivate();
        Assert.True(device.IsActive);
        Assert.Equal(DeviceStatus.Available, device.Status);
    }
}

using GHOST.Infrastructure.Persistence;

namespace GHOST.Tests.Operations;

/// <summary>
/// The external copy only protects the venue if it is on another disk. These tests prove the guard can tell, and that it
/// refuses the copy instead of reporting a second copy that is really the same one.
/// </summary>
public sealed class ExternalDriveGuardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghost-guard-" + Guid.NewGuid().ToString("N"));
    private readonly string _backups;
    private readonly string _external;

    public ExternalDriveGuardTests()
    {
        _backups = Path.Combine(_root, "backups");
        _external = Path.Combine(_root, "usb");
        Directory.CreateDirectory(_backups);
        Directory.CreateDirectory(_external);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void The_same_volume_serial_is_the_same_disk()
    {
        var guard = new ExternalDriveGuard(_ => "A1B2C3D4", () => Array.Empty<string>());

        var reason = guard.Check(_external, null, null, _backups);

        Assert.NotNull(reason);
        Assert.StartsWith("SAME_VOLUME:", reason);
    }

    [Fact]
    public void A_different_volume_serial_is_a_real_second_copy()
    {
        // Two drive letters, each reporting its own serial: the copy is genuinely on another disk.
        Assert.False(ExternalDriveGuard.SameVolume(@"E:\", @"C:\", root => root == @"E:\" ? "11111111" : "22222222"));
    }

    [Fact]
    public void A_windows_drive_letter_root_is_compared_when_no_serial_can_be_read()
    {
        Assert.True(ExternalDriveGuard.SameVolume(@"C:\", @"C:\"));
        Assert.False(ExternalDriveGuard.SameVolume(@"C:\", @"E:\"));
    }

    [Fact]
    public void The_single_unix_root_is_never_treated_as_a_shared_disk_by_itself()
    {
        // Without volume information, "/" says nothing about the disk, so two folders under it are not refused on that basis.
        Assert.False(ExternalDriveGuard.SameVolume("/", "/"));
        Assert.False(ExternalDriveGuard.IsSameVolume("/tmp/a/backups", "/mnt/usb"));
    }

    [Fact]
    public void A_share_root_is_compared_as_a_root()
    {
        Assert.True(ExternalDriveGuard.SameVolume(@"\\server\share\", @"\\server\share\"));
        Assert.False(ExternalDriveGuard.SameVolume(@"\\server\share\", @"\\other\share\"));
    }

    [Fact]
    public void Without_a_backup_folder_the_guard_behaves_as_before()
    {
        var guard = new ExternalDriveGuard(_ => "A1B2C3D4", () => Array.Empty<string>());

        Assert.Null(guard.Check(_external, null, null));
    }
}

using GHOST.Application.Backup;

namespace GHOST.Tests.Operations;

/// <summary>
/// The venue's realistic failures are a missing permission and a folder SQL Server cannot write. Each has to come back
/// with a code the admin's screen turns into Arabic that names the thing to fix, not with the server's English.
/// </summary>
public sealed class BackupFailureTextTests
{
    [Fact]
    public void A_missing_BACKUP_DATABASE_permission_is_named()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "BACKUP DATABASE permission denied in database 'GHOST'."));

        Assert.StartsWith(BackupFailureText.Permission + "BACKUP DATABASE", text);
        Assert.Contains("permission denied", text);
    }

    [Fact]
    public void A_missing_CREATE_DATABASE_permission_is_named_for_the_restore()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "CREATE DATABASE permission denied in database 'master'."));

        Assert.StartsWith(BackupFailureText.Permission + "CREATE DATABASE", text);
    }

    [Fact]
    public void A_folder_the_server_cannot_write_is_not_reported_as_a_permission_on_the_database()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "Cannot open backup device 'C:\\GHOST\\backups\\GHOST_20261211.bak'. Operating system error 5(Access is denied.)."));

        Assert.StartsWith(BackupFailureText.Folder, text);
    }

    [Fact]
    public void A_backup_file_that_is_no_longer_on_disk_is_not_reported_as_a_folder_problem()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "Cannot open backup device 'C:\\GHOST\\backups\\GHOST_20261211.bak'. Operating system error 2(The system cannot find the file specified.)."));

        Assert.StartsWith(BackupFailureText.File, text);
        Assert.Contains("no longer on disk", text);
    }

    [Fact]
    public void A_permission_failure_wrapped_in_another_exception_is_still_named()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "An error occurred while updating the entries.",
            new InvalidOperationException("BACKUP DATABASE permission denied in database 'GHOST'.")));

        Assert.StartsWith(BackupFailureText.Permission + "BACKUP DATABASE", text);
    }

    [Fact]
    public void A_file_that_is_not_a_backup_is_reported_as_the_file()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "The media family on device 'D:\\x.bak' is incorrectly formed. SQL Server cannot process this media family."));

        Assert.StartsWith(BackupFailureText.File, text);
    }

    [Fact]
    public void A_disk_without_room_is_reported_as_space_not_as_a_permission()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "Cannot open backup device 'C:\\GHOST\\backups\\GHOST.bak'. Operating system error 112(There is not enough space on the disk.)."));

        Assert.StartsWith(BackupFailureText.Space, text);
    }

    [Fact]
    public void A_restore_that_cannot_fit_is_reported_as_space()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "Could not allocate space for object 'dbo.Sales'. There is insufficient free space in the filegroup."));

        Assert.StartsWith(BackupFailureText.Space, text);
    }

    [Fact]
    public void An_unknown_failure_keeps_the_servers_own_message()
    {
        // Out of space used to be the example here; it is a named failure now, so the unknown case needs a message that
        // really is unknown to keep testing pass-through.
        var text = BackupFailureText.Describe(new IOException("The database is in an unexpected state."));

        Assert.Equal("The database is in an unexpected state.", text);
    }

    [Fact]
    public void A_long_message_is_cut_so_the_code_always_survives()
    {
        var text = BackupFailureText.Describe(new InvalidOperationException(
            "BACKUP DATABASE permission denied in database 'GHOST'. " + new string('x', 2000)));

        Assert.StartsWith(BackupFailureText.Permission, text);
        Assert.True(text.Length < 500, "the detail must stay short enough that the code is never truncated away");
    }
}

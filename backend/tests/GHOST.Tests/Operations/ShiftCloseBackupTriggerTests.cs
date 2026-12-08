using GHOST.API.Backup;
using GHOST.Application.Backup;
using GHOST.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GHOST.Tests.Operations;

/// <summary>
/// A shift close must never be blocked by its backup, and must never quietly end without one either. These tests prove
/// both, including that a broken backup reaches the log instead of the cashier's screen.
/// </summary>
[Collection("backup")]
public sealed class ShiftCloseBackupTriggerTests
{
    private const string Directory = "/tmp/ghost-backup-test";

    private sealed record Wiring(
        ShiftCloseBackupTrigger Trigger,
        FakeBackupGateway Gateway,
        FakeBackupRepository Records,
        RecordingLogger<ShiftCloseBackupTrigger> Log,
        FakeAuditTrail Audit);

    private static ScheduledBackupOptions On() => new()
    {
        Enabled = true,
        BackupOnShiftClose = true,
        Directory = Directory
    };

    private static Wiring New(ScheduledBackupOptions options)
    {
        var gateway = new FakeBackupGateway();
        var records = new FakeBackupRepository();
        var audit = new FakeAuditTrail();
        var handler = new BackupHandler(
            records, gateway, new FakeUnitOfWork(), audit, TimeProvider.System,
            new BackupOptions(options.Directory ?? Directory, options.RetentionCount,
                options.ExternalDirectory, options.ExternalDriveMarker, options.ExternalDriveId),
            new FakeDriveGuard(), new FakeSystemAuditTrail());
        var log = new RecordingLogger<ShiftCloseBackupTrigger>();
        var trigger = new ShiftCloseBackupTrigger(BackupScope.For(handler), Options.Create(options), log);
        return new Wiring(trigger, gateway, records, log, audit);
    }

    [Theory]
    [InlineData(false, true, Directory)] // backups off
    [InlineData(true, false, Directory)] // shift-close backups off
    [InlineData(true, true, null)] // no folder to write to
    [InlineData(true, true, "   ")]
    public async Task Does_nothing_unless_backups_are_on_for_shift_closes_and_a_folder_is_set(
        bool enabled, bool onShiftClose, string? directory)
    {
        var wiring = New(new ScheduledBackupOptions
        {
            Enabled = enabled,
            BackupOnShiftClose = onShiftClose,
            Directory = directory
        });

        Assert.False(wiring.Trigger.ShouldRun);
        await wiring.Trigger.FireAsync(Guid.NewGuid());

        Assert.Empty(wiring.Gateway.Backups);
        Assert.Empty(wiring.Records.Snapshot());
    }

    [Fact]
    public async Task Fires_a_shift_close_backup_for_the_user_who_closed_the_shift()
    {
        var actor = Guid.NewGuid();
        var wiring = New(On());
        Assert.True(wiring.Trigger.ShouldRun);

        await wiring.Trigger.FireAsync(actor);

        Assert.EndsWith("_ShiftClose.bak", Assert.Single(wiring.Gateway.Backups));
        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(BackupType.ShiftClose, record.Type);
        Assert.Equal(actor, record.RequestedById);
        Assert.Equal(BackupStatus.Succeeded, record.Status);
        Assert.Contains("Backup.Created", wiring.Audit.Actions);
    }

    [Fact]
    public async Task A_failing_backup_is_logged_and_never_reaches_the_closing_shift()
    {
        var wiring = New(On());
        wiring.Gateway.OnBackup = _ => throw new IOException("The backup folder is not writable.");

        await wiring.Trigger.FireAsync(Guid.NewGuid()); // must not throw

        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(BackupStatus.Failed, record.Status);
        Assert.Contains("not writable", record.Error);
        Assert.Contains(wiring.Log.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("Shift-close backup failed"));
    }

    [Fact]
    public async Task A_verified_backup_that_could_not_reach_the_external_drive_is_logged()
    {
        var options = On();
        options.ExternalDirectory = "/media/usb/ghost";
        var wiring = New(options);
        var handlerGuard = new FakeDriveGuard { Reason = "The backup drive is not connected." };
        var handler = new BackupHandler(
            wiring.Records, wiring.Gateway, new FakeUnitOfWork(), wiring.Audit, TimeProvider.System,
            new BackupOptions(Directory, options.RetentionCount, options.ExternalDirectory),
            handlerGuard, new FakeSystemAuditTrail());
        var trigger = new ShiftCloseBackupTrigger(BackupScope.For(handler), Options.Create(options), wiring.Log);

        await trigger.FireAsync(Guid.NewGuid());

        Assert.Contains(wiring.Log.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("external copy"));
        Assert.Empty(wiring.Gateway.Copied);
        Assert.NotNull(Assert.Single(wiring.Records.Snapshot()).ExternalCopyError);
    }

    [Fact]
    public async Task A_backup_that_cannot_even_start_is_logged_not_thrown()
    {
        var log = new RecordingLogger<ShiftCloseBackupTrigger>();

        var trigger = new ShiftCloseBackupTrigger(new ThrowingScopeFactory(), Options.Create(On()), log);

        await trigger.FireAsync(Guid.NewGuid());

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("crashed"));
    }
}

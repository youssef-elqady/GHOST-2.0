using GHOST.Application.Backup;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Operations;

/// <summary>
/// What one backup attempt must guarantee: an unverified file is never kept, a half-written file from a shutdown never
/// survives, and a backup that could not run is recorded instead of only logged.
/// </summary>
[Collection("backup")]
public sealed class BackupHandlerTests
{
    private sealed record Wiring(
        BackupHandler Handler,
        FakeBackupGateway Gateway,
        FakeBackupRepository Records,
        FakeUnitOfWork UnitOfWork,
        FakeAuditTrail Audit,
        FakeSystemAuditTrail SystemAudit,
        string Directory);

    private static Wiring New(int retention = 7, string? directory = null, TimeSpan? wait = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "ghost-backup-" + Guid.NewGuid().ToString("N")[..8]);
        var gateway = new FakeBackupGateway { WriteRealFiles = true };
        var records = new FakeBackupRepository();
        var unitOfWork = new FakeUnitOfWork();
        var audit = new FakeAuditTrail();
        var systemAudit = new FakeSystemAuditTrail();
        var handler = new BackupHandler(
            records, gateway, unitOfWork, audit, TimeProvider.System,
            new BackupOptions(directory ?? root, retention), new FakeDriveGuard(), systemAudit, wait);
        return new Wiring(handler, gateway, records, unitOfWork, audit, systemAudit, directory ?? root);
    }

    [Fact]
    public async Task A_backup_without_a_folder_fails_before_touching_anything()
    {
        var wiring = New(directory: "   ");

        var result = await wiring.Handler.RunAsync(BackupType.Manual, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Contains("Backup:Directory", result.Error);
        Assert.Empty(wiring.Gateway.Backups);
        Assert.Empty(wiring.Records.Snapshot());
    }

    [Fact]
    public async Task A_backup_that_fails_verification_is_deleted_and_recorded_as_failed()
    {
        var wiring = New();
        wiring.Gateway.OnVerify = _ => throw new InvalidOperationException(
            "RESTORE VERIFYONLY failed: the backup set is incomplete.");

        var result = await wiring.Handler.RunAsync(BackupType.Scheduled, null);

        Assert.False(result.IsSuccess);
        var path = Assert.Single(wiring.Gateway.Backups);
        Assert.False(File.Exists(path));
        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(BackupStatus.Failed, record.Status);
        Assert.Contains("VERIFYONLY", record.Error);
        Assert.Contains("Backup.Failed", wiring.SystemAudit.Actions);
        Assert.Equal(1, wiring.UnitOfWork.Saves);
    }

    [Fact]
    public async Task A_cancelled_backup_deletes_the_half_written_file_and_records_nothing()
    {
        var wiring = New();
        wiring.Gateway.OnBackup = _ => throw new OperationCanceledException();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => wiring.Handler.RunAsync(BackupType.Scheduled, null));

        var path = Assert.Single(wiring.Gateway.Backups);
        Assert.False(File.Exists(path));
        Assert.Contains(path, wiring.Gateway.Deleted);
        Assert.Empty(wiring.Records.Snapshot());
        Assert.Equal(0, wiring.UnitOfWork.Saves);
    }

    [Fact]
    public async Task A_second_backup_waits_for_the_running_one_instead_of_being_dropped()
    {
        var wiring = New(wait: TimeSpan.FromSeconds(30));
        var release = new TaskCompletionSource();
        wiring.Gateway.OnBackup = async _ =>
        {
            await release.Task;
            return new BackupFileResult(1024);
        };

        var first = wiring.Handler.RunAsync(BackupType.Scheduled, null);
        await wiring.Gateway.WaitForBackupsAsync(1);
        var second = wiring.Handler.RunAsync(BackupType.ShiftClose, Guid.NewGuid());

        await Task.Delay(150);
        Assert.False(second.IsCompleted, "the second backup must wait, not fail or run at the same time");

        release.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.All(results, r => Assert.True(r.IsSuccess, r.Error));
        Assert.Equal(2, wiring.Gateway.Backups.Count);
        Assert.Equal(2, wiring.Records.Snapshot().Count);
        Assert.DoesNotContain(wiring.Records.Snapshot(), r => r.Status == BackupStatus.Failed);
    }

    [Fact]
    public async Task A_backup_that_cannot_start_in_time_is_recorded_as_failed()
    {
        var actor = Guid.NewGuid();
        var wiring = New(wait: TimeSpan.FromMilliseconds(100));
        var release = new TaskCompletionSource();
        wiring.Gateway.OnBackup = async _ =>
        {
            await release.Task;
            return new BackupFileResult(1024);
        };

        var first = wiring.Handler.RunAsync(BackupType.Scheduled, null);
        await wiring.Gateway.WaitForBackupsAsync(1);
        var second = await wiring.Handler.RunAsync(BackupType.ShiftClose, actor);

        Assert.False(second.IsSuccess);
        Assert.Contains("did not run", second.Error);
        var failed = Assert.Single(wiring.Records.Snapshot(), r => r.Status == BackupStatus.Failed);
        Assert.Equal(BackupType.ShiftClose, failed.Type);
        Assert.Null(failed.FilePath);
        Assert.Contains("Backup.Failed", wiring.Audit.Actions);

        release.SetResult();
        Assert.True((await first).IsSuccess);
    }

    [Fact]
    public async Task Retention_keeps_the_newest_backups_and_marks_the_older_ones_pruned()
    {
        var wiring = New(retention: 3);
        var now = DateTimeOffset.UtcNow;
        for (var i = 1; i <= 4; i++)
        {
            var path = Path.Combine(wiring.Directory, $"GHOST_2026120{i}_030000_Scheduled.bak");
            Directory.CreateDirectory(wiring.Directory);
            File.WriteAllText(path, "old");
            await wiring.Records.AddAsync(
                BackupRecord.Succeeded(BackupType.Scheduled, path, 3, null, now.AddDays(-10 + i), now.AddDays(-10 + i)));
        }

        var result = await wiring.Handler.RunAsync(BackupType.Manual, Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        var live = wiring.Records.Snapshot().Where(r => r.Status == BackupStatus.Succeeded && r.PrunedAt is null).ToList();
        Assert.Equal(3, live.Count);
        Assert.Equal(2, wiring.Records.Snapshot().Count(r => r.PrunedAt is not null));
        Assert.All(wiring.Records.Snapshot().Where(r => r.PrunedAt is not null),
            r => Assert.False(File.Exists(r.FilePath!)));
    }

    [Fact]
    public async Task An_external_copy_failure_is_stored_on_the_record_and_audited()
    {
        var root = Path.Combine(Path.GetTempPath(), "ghost-backup-" + Guid.NewGuid().ToString("N")[..8]);
        var gateway = new FakeBackupGateway { WriteRealFiles = true };
        var records = new FakeBackupRepository();
        var audit = new FakeAuditTrail();
        var handler = new BackupHandler(
            records, gateway, new FakeUnitOfWork(), audit, TimeProvider.System,
            new BackupOptions(root, 7, Path.Combine(root, "usb")),
            new FakeDriveGuard { Reason = "The backup drive is not connected." }, new FakeSystemAuditTrail());

        var result = await handler.RunAsync(BackupType.Manual, Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.StartsWith("Failed:", result.Value!.ExternalCopy);
        Assert.Equal("The backup drive is not connected.", Assert.Single(records.Snapshot()).ExternalCopyError);
        Assert.Contains("Backup.ExternalCopyFailed", audit.Actions);
        Assert.Empty(gateway.Copied);
    }

    [Fact]
    public async Task A_successful_manual_backup_is_audited_for_the_admin_who_asked()
    {
        var actor = Guid.NewGuid();
        var wiring = New();

        var result = await wiring.Handler.RunAsync(BackupType.Manual, actor);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("Copied", result.Value!.ExternalCopy ?? "Copied"); // no external drive configured
        Assert.Contains("Backup.Created", wiring.Audit.Actions);
        Assert.Empty(wiring.SystemAudit.Actions);
        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(actor, record.RequestedById);
        Assert.NotNull(record.VerifiedAt);
        Assert.True(File.Exists(record.FilePath));
    }
}

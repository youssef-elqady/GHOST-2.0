using GHOST.Application.Backup;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Operations;

/// <summary>
/// The admin's restore test: it must only ever rehearse a backup GHOST wrote and verified, it must report what it proved,
/// and a rehearsal that leaves a restored copy on the server must never come back as a success.
/// </summary>
[Collection("backup")]
public sealed class RestoreRehearsalHandlerTests
{
    private sealed record Wiring(
        RestoreRehearsalHandler Handler,
        FakeRehearsalGateway Gateway,
        FakeBackupRepository Records,
        FakeAuditTrail Audit,
        FakeUnitOfWork UnitOfWork);

    private static Wiring New()
    {
        var records = new FakeBackupRepository();
        var gateway = new FakeRehearsalGateway();
        var audit = new FakeAuditTrail();
        var unitOfWork = new FakeUnitOfWork();
        var handler = new RestoreRehearsalHandler(
            records, gateway, unitOfWork, audit, TimeProvider.System, new FakeSystemAuditTrail());
        return new Wiring(handler, gateway, records, audit, unitOfWork);
    }

    private static BackupRecord Verified(string name, DateTimeOffset at, BackupStatus status = BackupStatus.Succeeded)
    {
        var path = Path.Combine(Path.GetTempPath(), "ghost-rehearsal", name);
        return status == BackupStatus.Succeeded
            ? BackupRecord.Succeeded(BackupType.Scheduled, path, 1024, null, at, at)
            : BackupRecord.Failed(BackupType.Scheduled, path, "failed", null, at);
    }

    [Fact]
    public async Task Without_a_verified_backup_nothing_is_restored()
    {
        var wiring = New();

        var result = await wiring.Handler.RunAsync(null, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.StartsWith(BackupFailureText.Restore, result.Error);
        Assert.Null(wiring.Gateway.BackupPath);
        Assert.Empty(wiring.Audit.Actions);
    }

    [Fact]
    public async Task A_failed_backup_is_never_rehearsed()
    {
        var wiring = New();
        await wiring.Records.AddAsync(Verified("bad.bak", DateTimeOffset.UtcNow, BackupStatus.Failed));

        var result = await wiring.Handler.RunAsync(null, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Null(wiring.Gateway.BackupPath);
    }

    [Fact]
    public async Task The_newest_verified_backup_is_the_one_restored()
    {
        var wiring = New();
        var older = Verified("older.bak", DateTimeOffset.UtcNow.AddDays(-1));
        var newer = Verified("newer.bak", DateTimeOffset.UtcNow);
        await wiring.Records.AddAsync(older);
        await wiring.Records.AddAsync(newer);

        var result = await wiring.Handler.RunAsync(null, Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(newer.FilePath, wiring.Gateway.BackupPath);
        Assert.Equal(newer.Id, result.Value!.BackupId);
    }

    [Fact]
    public async Task A_named_backup_is_rehearsed_only_when_it_is_still_a_verified_live_backup()
    {
        var wiring = New();
        var pruned = Verified("pruned.bak", DateTimeOffset.UtcNow);
        pruned.MarkPruned(DateTimeOffset.UtcNow);
        await wiring.Records.AddAsync(pruned);

        var result = await wiring.Handler.RunAsync(pruned.Id, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.StartsWith(BackupFailureText.Restore, result.Error);
        Assert.Null(wiring.Gateway.BackupPath);
    }

    [Fact]
    public async Task A_successful_rehearsal_reports_what_it_proved_and_is_audited()
    {
        var actor = Guid.NewGuid();
        var wiring = New();
        var backup = Verified("good.bak", DateTimeOffset.UtcNow);
        await wiring.Records.AddAsync(backup);
        wiring.Gateway.OnRehearse = _ => new RestoreRehearsalResult(
            "GHOST_SCRATCH_RESTORE_20261211_050000_ab12", TimeSpan.FromSeconds(4.5), 34, "20261208174748_V2J_SupplierPaymentsTreasurySource", 210, 34, true);

        var result = await wiring.Handler.RunAsync(null, actor);

        Assert.True(result.IsSuccess, result.Error);
        var dto = result.Value!;
        Assert.Equal("GHOST_SCRATCH_RESTORE_20261211_050000_ab12", dto.TargetDatabase);
        Assert.Equal(4500, dto.RestoreMilliseconds);
        Assert.Equal(34, dto.MigrationCount);
        Assert.Equal(210, dto.ProductRows);
        Assert.True(dto.SchemaMatchesLive);
        Assert.Contains("Backup.RehearsalSucceeded", wiring.Audit.Actions);
        Assert.Equal(1, wiring.UnitOfWork.Saves);
    }

    [Fact]
    public async Task A_copy_that_could_not_be_dropped_is_a_failure_not_a_success()
    {
        var wiring = New();
        await wiring.Records.AddAsync(Verified("good.bak", DateTimeOffset.UtcNow));
        wiring.Gateway.OnRehearse = _ => new RestoreRehearsalResult(
            "GHOST_SCRATCH_RESTORE_left_behind", TimeSpan.FromSeconds(4), 34, "V2T", 10, 34, false);

        var result = await wiring.Handler.RunAsync(null, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.Contains("GHOST_SCRATCH_RESTORE_left_behind", result.Error);
        Assert.Contains("Backup.RehearsalFailed", wiring.Audit.Actions);
    }

    [Fact]
    public async Task A_missing_CREATE_DATABASE_permission_comes_back_named()
    {
        var wiring = New();
        await wiring.Records.AddAsync(Verified("good.bak", DateTimeOffset.UtcNow));
        wiring.Gateway.OnRehearse = _ => throw new InvalidOperationException(
            "CREATE DATABASE permission denied in database 'master'.");

        var result = await wiring.Handler.RunAsync(null, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.StartsWith(BackupFailureText.Permission + "CREATE DATABASE", result.Error);
        Assert.Contains("Backup.RehearsalFailed", wiring.Audit.Actions);
        Assert.Equal(1, wiring.UnitOfWork.Saves);
    }

    [Fact]
    public async Task The_preflight_refusal_reaches_the_admin_as_the_same_permission_message()
    {
        // The gateway asks the server before it creates anything. Its refusal is already a code, and it must survive the
        // failure mapping unchanged, so the screen still explains the missing grant.
        var wiring = New();
        await wiring.Records.AddAsync(Verified("good.bak", DateTimeOffset.UtcNow));
        wiring.Gateway.OnRehearse = _ => throw new InvalidOperationException(
            BackupFailureText.Permission + "CREATE DATABASE — this login has no CREATE ANY DATABASE permission on the server.");

        var result = await wiring.Handler.RunAsync(null, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        Assert.StartsWith(BackupFailureText.Permission + "CREATE DATABASE", result.Error);
        Assert.Single(wiring.Records.Snapshot());
    }

    [Fact]
    public async Task A_cancelled_rehearsal_is_not_recorded_as_a_failure_of_the_backup()
    {
        var wiring = New();
        await wiring.Records.AddAsync(Verified("good.bak", DateTimeOffset.UtcNow));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        wiring.Gateway.OnRehearse = _ => throw new OperationCanceledException(cancelled.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => wiring.Handler.RunAsync(null, Guid.NewGuid(), cancelled.Token));

        Assert.Empty(wiring.Audit.Actions);
    }
}

/// <summary>The rehearsal gateway, answering what a test needs without a server.</summary>
internal sealed class FakeRehearsalGateway : IRestoreRehearsalGateway
{
    public string? BackupPath { get; private set; }

    public Func<string, RestoreRehearsalResult>? OnRehearse { get; set; }

    public Task<RestoreRehearsalResult> RehearseAsync(string backupFilePath, CancellationToken cancellationToken = default)
    {
        BackupPath = backupFilePath;
        return Task.FromResult(OnRehearse is null
            ? new RestoreRehearsalResult("GHOST_SCRATCH_RESTORE_default", TimeSpan.FromSeconds(3), 34, "V2T", 100, 34, true)
            : OnRehearse(backupFilePath));
    }
}

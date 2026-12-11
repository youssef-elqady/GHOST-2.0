using GHOST.Application.Backup;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Operations;

/// <summary>
/// A backup is two jobs, and the venue needs to see them apart: how long the server took to write the file, and how long
/// it took to prove the file is restorable. One combined number hides whichever of the two is the slow one.
/// </summary>
[Collection("backup")]
public sealed class BackupTimingTests
{
    private sealed record Wiring(
        BackupHandler Handler,
        FakeBackupGateway Gateway,
        FakeBackupRepository Records,
        ScriptedTimeProvider Time);

    private static Wiring New(params long[] ticks)
    {
        var root = Path.Combine(Path.GetTempPath(), "ghost-timing-" + Guid.NewGuid().ToString("N")[..8]);
        var gateway = new FakeBackupGateway { WriteRealFiles = true };
        var records = new FakeBackupRepository();
        var time = new ScriptedTimeProvider(ticks);
        var handler = new BackupHandler(
            records, gateway, new FakeUnitOfWork(), new FakeAuditTrail(), time,
            new BackupOptions(root, 7), new FakeDriveGuard(), new FakeSystemAuditTrail());
        return new Wiring(handler, gateway, records, time);
    }

    [Fact]
    public async Task The_backup_and_the_verification_are_timed_separately()
    {
        // backup start 0, backup measured at 250, verify start 250, verify measured at 1250: 250 ms and 1000 ms.
        var wiring = New(0, 250, 250, 1250);

        var result = await wiring.Handler.RunAsync(BackupType.Scheduled, null);

        Assert.True(result.IsSuccess, result.Error);
        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(250, record.BackupDurationMs);
        Assert.Equal(1000, record.VerifyDurationMs);
        Assert.Equal(250, result.Value!.BackupDurationMs);
        Assert.Equal(1000, result.Value.VerifyDurationMs);
    }

    [Fact]
    public async Task A_backup_that_fails_verification_keeps_the_time_it_did_take_and_no_verify_time()
    {
        var wiring = New(0, 500, 500);
        wiring.Gateway.OnVerify = _ => throw new InvalidOperationException(
            "RESTORE VERIFYONLY failed: the backup set is incomplete.");

        var result = await wiring.Handler.RunAsync(BackupType.Manual, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(BackupStatus.Failed, record.Status);
        Assert.Equal(500, record.BackupDurationMs);
        Assert.Null(record.VerifyDurationMs);
    }

    [Fact]
    public async Task A_backup_that_never_wrote_a_file_still_records_how_long_it_tried()
    {
        var wiring = New(0, 700);
        wiring.Gateway.OnBackup = _ => throw new InvalidOperationException("The backup device is not ready.");

        var result = await wiring.Handler.RunAsync(BackupType.ShiftClose, Guid.NewGuid());

        Assert.False(result.IsSuccess);
        var record = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(700, record.BackupDurationMs);
        Assert.Null(record.VerifyDurationMs);
        Assert.Null(record.VerifiedAt);
    }
}

/// <summary>
/// Timestamps handed out in the order the code asks for them, one tick per millisecond, so a duration is a number a test
/// can assert instead of a real clock reading it has to accept.
/// </summary>
internal sealed class ScriptedTimeProvider : TimeProvider
{
    private readonly Queue<long> _script;
    private long _last;

    public ScriptedTimeProvider(params long[] ticks)
    {
        _script = new Queue<long>(ticks);
        _last = ticks.Length > 0 ? ticks[^1] : 0;
    }

    public override long TimestampFrequency => 1000;

    public override long GetTimestamp()
    {
        if (_script.Count > 0) _last = _script.Dequeue();
        return _last;
    }

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

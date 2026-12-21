using GHOST.API.Backup;
using GHOST.Application.Backup;
using GHOST.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GHOST.Tests.Operations;

/// <summary>
/// The daily backup is the one thing nobody watches: if it stops running, the venue finds out on the day it needs a
/// restore. These tests drive the real scheduler with a clock the test moves, so "it runs at 03:00 and again the next
/// day" is proven instead of assumed.
/// </summary>
[Collection("backup")]
public sealed class ScheduledBackupServiceTests
{
    private const string Directory = "/tmp/ghost-backup-test";

    private sealed record Wiring(
        ScheduledBackupService Service,
        FakeBackupGateway Gateway,
        FakeBackupRepository Records,
        RecordingLogger<ScheduledBackupService> Log,
        ManualTimeProvider Time,
        FakeDriveGuard Guard);

    private static Wiring NewService(
        ScheduledBackupOptions options,
        DateTimeOffset? start = null,
        TimeZoneInfo? zone = null,
        TimeSpan? waitForRunningBackup = null)
    {
        var time = new ManualTimeProvider(start ?? new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero), zone);
        var gateway = new FakeBackupGateway();
        var records = new FakeBackupRepository();
        var guard = new FakeDriveGuard();
        var handler = new BackupHandler(
            records, gateway, new FakeUnitOfWork(), new FakeAuditTrail(), time,
            new BackupOptions(options.Directory ?? Directory, options.RetentionCount,
                options.ExternalDirectory, options.ExternalDriveMarker, options.ExternalDriveId),
            guard, new FakeSystemAuditTrail(), waitForRunningBackup);
        var log = new RecordingLogger<ScheduledBackupService>();
        var service = new ScheduledBackupService(BackupScope.For(handler), Options.Create(options), time, log);
        return new Wiring(service, gateway, records, log, time, guard);
    }

    private static ScheduledBackupOptions Enabled(string dailyAt = "03:00") => new()
    {
        Enabled = true,
        Directory = Directory,
        DailyAt = dailyAt
    };

    [Fact]
    public async Task Disabled_backups_never_run_and_the_service_ends_at_once()
    {
        var wiring = NewService(new ScheduledBackupOptions { Enabled = false, Directory = Directory });

        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(wiring.Gateway.Backups);
        Assert.Empty(wiring.Records.Snapshot());
    }

    [Theory]
    [InlineData(null, "03:00")]
    [InlineData("", "03:00")]
    [InlineData("   ", "03:00")]
    [InlineData(Directory, "not a time")]
    [InlineData(Directory, "25:00")]
    public async Task An_enabled_scheduler_with_unusable_configuration_stops_and_says_why(string? directory, string dailyAt)
    {
        var wiring = NewService(new ScheduledBackupOptions { Enabled = true, Directory = directory, DailyAt = dailyAt });

        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(wiring.Gateway.Backups);
        Assert.Contains(wiring.Log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Runs_at_the_configured_time_and_again_the_next_day()
    {
        var wiring = NewService(Enabled(), new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero));
        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Time.WaitForTimersAsync(1);

        wiring.Time.Advance(TimeSpan.FromMinutes(119)); // 02:59
        await Task.Delay(100);
        Assert.Empty(wiring.Gateway.Backups);

        wiring.Time.Advance(TimeSpan.FromMinutes(1)); // 03:00
        await wiring.Gateway.WaitForBackupsAsync(1);
        await FakeBackupGateway.WaitForAsync(() => wiring.Records.Snapshot().Count == 1);

        Assert.EndsWith("_Scheduled.bak", wiring.Gateway.Backups[0]);
        var first = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(BackupStatus.Succeeded, first.Status);
        Assert.Equal(BackupType.Scheduled, first.Type);
        Assert.Null(first.RequestedById);
        Assert.Single(wiring.Gateway.Verified);
        Assert.Contains(wiring.Records.Snapshot(), r => r.VerifiedAt is not null);

        wiring.Time.Advance(TimeSpan.FromHours(23)); // 02:00 the next day
        await Task.Delay(100);
        Assert.Single(wiring.Gateway.Backups);

        wiring.Time.Advance(TimeSpan.FromHours(1)); // 03:00 the next day
        await wiring.Gateway.WaitForBackupsAsync(2);
        await FakeBackupGateway.WaitForAsync(() => wiring.Records.Snapshot().Count == 2);

        await wiring.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failed_backup_is_logged_and_the_scheduler_keeps_going()
    {
        var wiring = NewService(Enabled());
        wiring.Gateway.OnBackup = _ => throw new IOException("There is not enough space on the disk.");
        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Time.WaitForTimersAsync(1);

        wiring.Time.Advance(TimeSpan.FromHours(2));
        await wiring.Gateway.WaitForBackupsAsync(1);
        await FakeBackupGateway.WaitForAsync(() => wiring.Records.Snapshot().Count == 1);

        var failed = Assert.Single(wiring.Records.Snapshot());
        Assert.Equal(BackupStatus.Failed, failed.Status);
        Assert.Contains("not enough space", failed.Error);
        // The service saves the record first and logs the failure after it, so the record count does not mean the line
        // is there yet: wait for the line itself, then assert it. RecordingLogger enqueues on the logging thread.
        await FakeBackupGateway.WaitForAsync(() =>
            wiring.Log.Entries.Any(e => e.Level == LogLevel.Error && e.Message.Contains("Scheduled backup failed")));
        Assert.Contains(wiring.Log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Scheduled backup failed"));

        wiring.Time.Advance(TimeSpan.FromHours(24));
        await wiring.Gateway.WaitForBackupsAsync(2);
        await FakeBackupGateway.WaitForAsync(() => wiring.Records.Snapshot().Count == 2);

        await wiring.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_crashing_backup_never_stops_the_scheduler()
    {
        var wiring = NewService(Enabled());
        wiring.Gateway.OnVerify = _ => throw new OutOfMemoryException("the verification blew up");
        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Time.WaitForTimersAsync(1);

        wiring.Time.Advance(TimeSpan.FromHours(2));
        await wiring.Gateway.WaitForBackupsAsync(1);
        await FakeBackupGateway.WaitForAsync(() => wiring.Records.Snapshot().Count == 1);

        wiring.Time.Advance(TimeSpan.FromHours(24));
        await wiring.Gateway.WaitForBackupsAsync(2);

        await wiring.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_verified_backup_that_could_not_reach_the_external_drive_is_logged()
    {
        var options = Enabled();
        options.ExternalDirectory = "/media/usb/ghost";
        var wiring = NewService(options);
        wiring.Guard.Reason = "The backup drive is not connected.";
        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Time.WaitForTimersAsync(1);

        wiring.Time.Advance(TimeSpan.FromHours(2));
        await wiring.Gateway.WaitForBackupsAsync(1);
        await FakeBackupGateway.WaitForAsync(() => wiring.Records.Snapshot().Count == 1);

        // Same as above: the record is saved inside the handler, the external-copy line is logged after it returns.
        await FakeBackupGateway.WaitForAsync(() =>
            wiring.Log.Entries.Any(e => e.Level == LogLevel.Error && e.Message.Contains("external copy")));
        Assert.Contains(wiring.Log.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("external copy"));
        Assert.Empty(wiring.Gateway.Copied);

        await wiring.Service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stopping_the_host_ends_the_scheduler_without_a_backup()
    {
        var wiring = NewService(Enabled());
        await wiring.Service.StartAsync(CancellationToken.None);
        await wiring.Time.WaitForTimersAsync(1);

        wiring.Time.Advance(TimeSpan.FromMinutes(30));
        await wiring.Service.StopAsync(CancellationToken.None);
        await wiring.Service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(wiring.Gateway.Backups);
        Assert.Empty(wiring.Records.Snapshot());
    }

    [Theory]
    [InlineData(1, 0, 120)] // 01:00 -> 03:00 is two hours away
    [InlineData(2, 59, 1)]
    [InlineData(3, 0, 1440)] // exactly at the run time: today's has just gone, so tomorrow
    [InlineData(4, 30, 1350)]
    [InlineData(23, 59, 181)]
    public void NextRunDelay_counts_to_the_next_occurrence(int hour, int minute, int expectedMinutes)
    {
        var now = new DateTimeOffset(2026, 12, 7, hour, minute, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes),
            ScheduledBackupService.NextRunDelay(now, new TimeOnly(3, 0), TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_daily_run_lands_on_0300_local_on_the_morning_the_clocks_spring_forward()
    {
        var zone = DstZone();
        // Saturday 28 March 2026, 22:00 standard time (+01). The clocks jump to +02 at 02:00 on Sunday.
        var now = new DateTimeOffset(2026, 3, 28, 22, 0, 0, TimeSpan.FromHours(1));

        var next = ScheduledBackupService.NextRunAt(now, new TimeOnly(3, 0), zone);

        Assert.Equal(TimeSpan.FromHours(2), next.Offset);
        Assert.Equal(3, next.Hour);
        Assert.Equal(new DateTime(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc), next.UtcDateTime);
    }

    [Fact]
    public void The_daily_run_lands_on_0300_local_on_the_morning_the_clocks_fall_back()
    {
        var zone = DstZone();
        // Saturday 24 October 2026, 22:00 summer time (+02). The clocks go back to +01 at 03:00 on Sunday.
        var now = new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.FromHours(2));

        var next = ScheduledBackupService.NextRunAt(now, new TimeOnly(3, 0), zone);

        Assert.Equal(TimeSpan.FromHours(1), next.Offset);
        Assert.Equal(3, next.Hour);
        Assert.Equal(new DateTime(2026, 10, 25, 2, 0, 0, DateTimeKind.Utc), next.UtcDateTime);
    }

    [Fact]
    public void A_run_time_the_clocks_skip_happens_at_the_first_real_moment_after_it()
    {
        var zone = DstZone();
        var now = new DateTimeOffset(2026, 3, 28, 22, 0, 0, TimeSpan.FromHours(1));

        var next = ScheduledBackupService.NextRunAt(now, new TimeOnly(2, 30), zone);

        Assert.Equal(TimeSpan.FromHours(2), next.Offset);
        Assert.Equal(3, next.Hour);
        Assert.Equal(0, next.Minute);
    }

    [Fact]
    public void A_zone_whose_rules_cannot_be_read_still_produces_a_future_run()
    {
        var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.FromHours(2));

        var next = ScheduledBackupService.NextRunAt(now, new TimeOnly(3, 0), TimeZoneInfo.Utc);

        Assert.True(next > now);
        Assert.Equal(3, next.Hour);
    }

    /// <summary>A zone that behaves like the one the venue runs on: +01 in winter, +02 in summer.</summary>
    private static TimeZoneInfo DstZone()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2020, 1, 1),
            new DateTime(2035, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday));

        return TimeZoneInfo.CreateCustomTimeZone(
            "GHOST-TEST-DST", TimeSpan.FromHours(1), "GHOST test standard", "GHOST test standard",
            "GHOST test daylight", new[] { rule });
    }
}

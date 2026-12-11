using GHOST.Application.Backup;
using GHOST.Domain.Entities;

namespace GHOST.API.Backup;

public sealed class ScheduledBackupOptions
{
    public const string SectionName = "Backup";

    public bool Enabled { get; set; }

    /// <summary>Folder SQL Server writes to. Required when backups are enabled.</summary>
    public string? Directory { get; set; }

    public int RetentionCount { get; set; } = 7;

    /// <summary>Second location (for example an external drive). Every verified backup is copied here and the newest RetentionCount are kept.</summary>
    public string? ExternalDirectory { get; set; }

    /// <summary>
    /// Full path of a marker file at the root of the external drive (for example E:\.ghost-backup-drive).
    /// Together with ExternalDriveId it ties backups to that physical drive, not to a drive letter.
    /// </summary>
    public string? ExternalDriveMarker { get; set; }

    /// <summary>Expected content of the marker file. Copies are refused when it is missing or different.</summary>
    public string? ExternalDriveId { get; set; }

    /// <summary>Also back up after each shift close.</summary>
    public bool BackupOnShiftClose { get; set; } = true;

    /// <summary>Daily run time, local server time, HH:mm.</summary>
    public string DailyAt { get; set; } = "03:00";
}

/// <summary>Runs one scheduled backup a day. Failures are recorded and logged, never thrown into the host.</summary>
public sealed class ScheduledBackupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ScheduledBackupOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ScheduledBackupService> _logger;

    public ScheduledBackupService(
        IServiceScopeFactory scopes,
        Microsoft.Extensions.Options.IOptions<ScheduledBackupOptions> options,
        TimeProvider time,
        ILogger<ScheduledBackupService> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        if (string.IsNullOrWhiteSpace(_options.Directory) || !TimeOnly.TryParse(_options.DailyAt, out var at))
        {
            _logger.LogError("Backup is enabled but Backup:Directory or Backup:DailyAt is invalid. Scheduler not started.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = NextRunDelay(_time.GetLocalNow(), at, _time.LocalTimeZone);
            try
            {
                // The injected clock owns the wait as well as the reading, so a moved clock moves the wake-up with it.
                await Task.Delay(delay, _time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var scope = _scopes.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<BackupHandler>();
                var result = await handler.RunAsync(BackupType.Scheduled, null, stoppingToken);
                if (!result.IsSuccess)
                    _logger.LogError("Scheduled backup failed: {Error}", result.Error);
                else if (result.Value!.ExternalCopy is { } copy && copy != GHOST.Application.Backup.BackupHandler.ExternalCopyDone)
                    _logger.LogError("Scheduled backup external copy problem: {Copy}", copy);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Scheduled backup crashed.");
            }
        }
    }

    public static TimeSpan NextRunDelay(DateTimeOffset localNow, TimeOnly at, TimeZoneInfo? zone = null)
        => NextRunAt(localNow, at, zone) - localNow;

    /// <summary>
    /// The next time the local wall clock shows <paramref name="at"/>. Today's offset is not the offset of a future local
    /// time: on the two mornings a year the clocks move, taking today's offset would run the backup an hour early or an
    /// hour late, so the zone's rules for that day decide the offset instead.
    /// </summary>
    public static DateTimeOffset NextRunAt(DateTimeOffset localNow, TimeOnly at, TimeZoneInfo? zone = null)
    {
        var timeZone = zone ?? TimeZoneInfo.Local;
        var wallClock = localNow.DateTime.Date.Add(at.ToTimeSpan());
        if (wallClock <= localNow.DateTime)
            wallClock = wallClock.AddDays(1);

        var next = ToInstant(wallClock, localNow.Offset, timeZone);

        // A zone that jumps backwards by more than the time left in the day would otherwise land behind now.
        if (next <= localNow)
            next = ToInstant(wallClock.AddDays(1), localNow.Offset, timeZone);

        return next;
    }

    private static DateTimeOffset ToInstant(DateTime wallClock, TimeSpan offsetNow, TimeZoneInfo zone)
    {
        try
        {
            // On the morning the clocks spring forward this local time may not exist at all: run at the first real
            // moment after the jump rather than skipping the day's backup.
            var guard = 0;
            while (zone.IsInvalidTime(wallClock) && guard++ < 96)
                wallClock = wallClock.AddMinutes(15);

            var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified), zone);
            return new DateTimeOffset(utc, TimeSpan.Zero).ToOffset(zone.GetUtcOffset(utc));
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException
                                              or ArgumentException)
        {
            // A machine without usable time-zone data still backs up, on the offset it is running on right now.
            return new DateTimeOffset(DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified), offsetNow);
        }
    }
}

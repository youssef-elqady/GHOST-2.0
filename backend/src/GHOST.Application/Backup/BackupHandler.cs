using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;

namespace GHOST.Application.Backup;

public sealed record BackupOptions(
    string Directory,
    int RetentionCount,
    string? ExternalDirectory = null,
    string? ExternalDriveMarker = null,
    string? ExternalDriveId = null);

/// <summary>
/// Checks that the external destination is the right, present and writable drive before anything is copied.
/// Returns null when the drive is acceptable, otherwise the reason. Never creates the drive's root.
/// </summary>
public interface IExternalDriveGuard
{
    /// <param name="backupDirectory">The folder the backups are written to. A copy that lands on the same volume is not
    /// a second copy of anything, so the guard refuses it when this is given.</param>
    string? Check(string externalDirectory, string? markerPath, string? expectedDriveId, string? backupDirectory = null);

    /// <summary>
    /// When the drive letter changed but the drive identity (marker id and volume serial) matches, returns the
    /// directory and marker path on the letter the drive has now. Otherwise returns the inputs unchanged.
    /// </summary>
    (string Directory, string? Marker) Relocate(string externalDirectory, string? markerPath, string? expectedDriveId)
        => (externalDirectory, markerPath);
}

public sealed record BackupFileResult(long? SizeBytes);

/// <summary>Talks to the database server and the file system. Implemented in Infrastructure.</summary>
public interface IDatabaseBackupGateway
{
    /// <summary>Writes a checksummed backup to <paramref name="filePath"/>.</summary>
    Task<BackupFileResult> BackupAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>RESTORE VERIFYONLY with CHECKSUM. Throws when the file is unreadable or corrupt.</summary>
    Task VerifyAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies a verified backup to a second location (for example an external drive) and keeps the newest
    /// <paramref name="keep"/> GHOST_*.bak files there. Returns null on success or the error text.
    /// </summary>
    Task<string?> CopyToExternalAsync(string filePath, string externalDirectory, int keep, CancellationToken cancellationToken = default);

    /// <summary>Best effort. Returns false when the file could not be removed.</summary>
    bool TryDelete(string filePath);
}

public sealed record BackupDto(
    Guid Id,
    string Type,
    string Status,
    string? FilePath,
    long? SizeBytes,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset? PrunedAt,
    string? ExternalCopy = null,
    int? BackupDurationMs = null,
    int? VerifyDurationMs = null);

/// <summary>
/// Backup with verification and retention (SRS FR-81). A backup only counts as succeeded after
/// RESTORE VERIFYONLY passes. Only one backup runs at a time.
/// </summary>
public sealed class BackupHandler
{

    /// <summary>
    /// Machine token for a landed external copy. The note column used to print the English word "Copied" straight to the
    /// admin; the UI turns this token into Arabic in frontend/lib/labels.ts, like every other note code (11 Dec 2026).
    /// </summary>
    public const string ExternalCopyDone = "COPIED";
    /// <summary>How long a backup waits for the one already running before it gives up and says so.</summary>
    public static readonly TimeSpan DefaultWaitForRunningBackup = TimeSpan.FromMinutes(5);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly IBackupRepository _records;
    private readonly IDatabaseBackupGateway _gateway;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly TimeProvider _time;
    private readonly BackupOptions _options;
    private readonly IExternalDriveGuard? _driveGuard;
    private readonly ISystemAuditTrail? _systemAudit;
    private readonly TimeSpan _waitForRunningBackup;

    public BackupHandler(
        IBackupRepository records,
        IDatabaseBackupGateway gateway,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        TimeProvider time,
        BackupOptions options,
        IExternalDriveGuard? driveGuard = null,
        ISystemAuditTrail? systemAudit = null,
        TimeSpan? waitForRunningBackup = null)
    {
        _driveGuard = driveGuard;
        _systemAudit = systemAudit;
        _records = records;
        _gateway = gateway;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _time = time;
        _options = options;
        _waitForRunningBackup = waitForRunningBackup ?? DefaultWaitForRunningBackup;
    }

    public async Task<IReadOnlyList<BackupDto>> ListAsync(int take, CancellationToken cancellationToken = default)
        => (await _records.ListAsync(Math.Clamp(take, 1, 100), cancellationToken)).Select(ToDto).ToList();

    public async Task<Result<BackupDto>> RunAsync(
        BackupType type, Guid? actorUserId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.Directory))
            return Result<BackupDto>.Failure("Backup:Directory is not configured.");

        // A shift-close backup is the one that has to capture the shift that just closed. Dropping it because the daily
        // backup happened to be running would leave the venue with no backup of that shift, so it waits instead.
        if (!await Gate.WaitAsync(_waitForRunningBackup, cancellationToken))
            return await RecordSkippedAsync(type, actorUserId, cancellationToken);

        try
        {
            var now = _time.GetUtcNow();
            var fileName = $"GHOST_{now:yyyyMMdd_HHmmss}_{type}.bak";
            var filePath = Path.Combine(_options.Directory, fileName);

            BackupRecord record;
            // The two halves are timed on their own: a backup that takes seconds and a verification that takes minutes
            // are two different problems for the venue, and one number for both would hide whichever is slow.
            var backupStarted = _time.GetTimestamp();
            try
            {
                var written = await _gateway.BackupAsync(filePath, cancellationToken);
                var backupDuration = _time.GetElapsedTime(backupStarted);
                var verifyStarted = _time.GetTimestamp();
                await _gateway.VerifyAsync(filePath, cancellationToken);
                record = BackupRecord.Succeeded(type, filePath, written.SizeBytes, actorUserId, now, _time.GetUtcNow(),
                    Milliseconds(backupDuration), Milliseconds(_time.GetElapsedTime(verifyStarted)));
            }
            catch (OperationCanceledException)
            {
                // A shutdown in the middle of BACKUP DATABASE leaves a truncated file that the restore runbook would
                // offer as the newest backup. It is never kept, and no record pretends a backup happened.
                _gateway.TryDelete(filePath);
                throw;
            }
            catch (Exception exception)
            {
                // A failed or unverifiable file is never kept as a usable backup.
                _gateway.TryDelete(filePath);
                record = BackupRecord.Failed(type, filePath, BackupFailureText.Describe(exception), actorUserId, now,
                    Milliseconds(_time.GetElapsedTime(backupStarted)));
            }

            await _records.AddAsync(record, cancellationToken);
            if (actorUserId is null && record.Status == BackupStatus.Failed)
                _systemAudit?.Record("Backup.Failed", "BackupRecord", record.Id.ToString(),
                    JsonSerializer.Serialize(new { type = type.ToString(), record.Error }));
            if (actorUserId is { } actor)
                _audit.Record(actor, record.Status == BackupStatus.Succeeded ? "Backup.Created" : "Backup.Failed",
                    "BackupRecord", record.Id.ToString(),
                    JsonSerializer.Serialize(new { type = type.ToString(), record.FilePath }));

            string? externalCopy = null;
            if (record.Status == BackupStatus.Succeeded)
            {
                await PruneAsync(record, cancellationToken);
                if (!string.IsNullOrWhiteSpace(_options.ExternalDirectory) && record.FilePath is not null)
                {
                    // Identity, presence and writability first. Nothing is copied to a wrong or missing drive,
                    // and a copy only counts after the size check inside CopyToExternalAsync.
                    var (externalDirectory, externalMarker) = _driveGuard?.Relocate(
                        _options.ExternalDirectory, _options.ExternalDriveMarker, _options.ExternalDriveId)
                        ?? (_options.ExternalDirectory, _options.ExternalDriveMarker);
                    var failure = _driveGuard?.Check(
                        externalDirectory, externalMarker, _options.ExternalDriveId, _options.Directory);
                    failure ??= await _gateway.CopyToExternalAsync(
                        record.FilePath, externalDirectory, Math.Max(_options.RetentionCount, 1), cancellationToken);
                    externalCopy = failure is null ? ExternalCopyDone : "Failed: " + failure;
                    if (failure is null)
                        record.MarkExternalCopied(_time.GetUtcNow());
                    else
                    {
                        record.MarkExternalCopyFailed(failure);
                        var details = JsonSerializer.Serialize(new { _options.ExternalDirectory, failure });
                        if (actorUserId is { } who)
                            _audit.Record(who, "Backup.ExternalCopyFailed", "BackupRecord", record.Id.ToString(), details);
                        else
                            _systemAudit?.Record("Backup.ExternalCopyFailed", "BackupRecord", record.Id.ToString(), details);
                    }
                }
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return record.Status == BackupStatus.Succeeded
                ? Result<BackupDto>.Success(ToDto(record) with { ExternalCopy = externalCopy })
                : Result<BackupDto>.Failure("Backup failed: " + record.Error);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// A backup that never started is still a backup the venue did not get, so it is recorded and audited like any
    /// other failure: it then reaches the admin as a BackupFailed alert instead of only reaching a log file.
    /// </summary>
    private async Task<Result<BackupDto>> RecordSkippedAsync(
        BackupType type, Guid? actorUserId, CancellationToken cancellationToken)
    {
        var error = $"Another backup was still running after {_waitForRunningBackup.TotalMinutes:0.#} minutes, so this one did not run.";
        var record = BackupRecord.Failed(type, null, error, actorUserId, _time.GetUtcNow());
        await _records.AddAsync(record, cancellationToken);
        if (actorUserId is { } actor)
            _audit.Record(actor, "Backup.Failed", "BackupRecord", record.Id.ToString(),
                JsonSerializer.Serialize(new { type = type.ToString(), record.Error }));
        else
            _systemAudit?.Record("Backup.Failed", "BackupRecord", record.Id.ToString(),
                JsonSerializer.Serialize(new { type = type.ToString(), record.Error }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<BackupDto>.Failure("Backup failed: " + error);
    }

    private async Task PruneAsync(BackupRecord justCreated, CancellationToken cancellationToken)
    {
        var live = (await _records.ListLiveAsync(cancellationToken))
            .Where(r => r.Id != justCreated.Id)
            .OrderByDescending(r => r.CreatedAt)
            .ToList();

        // Keep the newest N including the one just made.
        foreach (var old in live.Skip(Math.Max(0, _options.RetentionCount - 1)))
        {
            if (old.FilePath is null || _gateway.TryDelete(old.FilePath))
                old.MarkPruned(_time.GetUtcNow());
        }
    }

    private static int Milliseconds(TimeSpan elapsed)
        => elapsed <= TimeSpan.Zero ? 0 : (int)Math.Round(elapsed.TotalMilliseconds);

    private static BackupDto ToDto(BackupRecord r) => new(
        r.Id, r.Type.ToString(), r.Status.ToString(), r.FilePath, r.SizeBytes, r.Error,
        r.CreatedAt, r.VerifiedAt, r.PrunedAt, BackupDurationMs: r.BackupDurationMs, VerifyDurationMs: r.VerifyDurationMs);
}

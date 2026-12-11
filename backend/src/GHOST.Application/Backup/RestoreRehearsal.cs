using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;

namespace GHOST.Application.Backup;

/// <summary>
/// What a rehearsal proved. <see cref="DatabaseDropped"/> is part of the answer on purpose: a rehearsal that leaves a
/// restored copy behind is not a success, whatever else it proved.
/// </summary>
public sealed record RestoreRehearsalResult(
    string TargetDatabase,
    TimeSpan RestoreDuration,
    int MigrationCount,
    string? LatestMigration,
    int ProductRows,
    int LiveMigrationCount,
    bool DatabaseDropped);

/// <summary>Restores a backup into a throwaway database and proves the copy is one the venue could operate on.</summary>
public interface IRestoreRehearsalGateway
{
    /// <summary>
    /// RESTORE the file into a NEW database whose name says it is a scratch restore, prove it opens and carries the
    /// schema, then drop it. Never restores over an existing database, never uses REPLACE, and never writes to the venue
    /// database. When anything fails the scratch database is still dropped before the failure is reported.
    /// </summary>
    Task<RestoreRehearsalResult> RehearseAsync(string backupFilePath, CancellationToken cancellationToken = default);
}

public sealed record RestoreRehearsalDto(
    Guid BackupId,
    string BackupPath,
    string TargetDatabase,
    int RestoreMilliseconds,
    int MigrationCount,
    string? LatestMigration,
    int ProductRows,
    bool SchemaMatchesLive,
    DateTimeOffset CompletedAt);

/// <summary>
/// The admin's restore test: take a backup that GHOST itself verified, restore it, prove the copy is usable, drop it.
/// The venue database is only read, and only a backup GHOST recorded can be rehearsed, so this endpoint cannot be used
/// to restore an arbitrary file.
/// </summary>
public sealed class RestoreRehearsalHandler
{
    private readonly IBackupRepository _records;
    private readonly IRestoreRehearsalGateway _gateway;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly ISystemAuditTrail? _systemAudit;
    private readonly TimeProvider _time;

    public RestoreRehearsalHandler(
        IBackupRepository records,
        IRestoreRehearsalGateway gateway,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        TimeProvider time,
        ISystemAuditTrail? systemAudit = null)
    {
        _records = records;
        _gateway = gateway;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _time = time;
        _systemAudit = systemAudit;
    }

    public async Task<Result<RestoreRehearsalDto>> RunAsync(
        Guid? backupId, Guid? actorUserId, CancellationToken cancellationToken = default)
    {
        // Only a backup that GHOST wrote and verified, and that is still on disk, can be rehearsed.
        var live = await _records.ListLiveAsync(cancellationToken);
        var record = backupId is { } id
            ? live.FirstOrDefault(r => r.Id == id)
            : live.OrderByDescending(r => r.CreatedAt).FirstOrDefault();

        if (record is null)
            return Result<RestoreRehearsalDto>.Failure(backupId is null
                ? BackupFailureText.Restore + "There is no verified backup to rehearse yet. Run a backup first."
                : BackupFailureText.Restore + "That backup is not a verified backup that still exists on disk.");

        if (record.FilePath is null || record.VerifiedAt is null)
            return Result<RestoreRehearsalDto>.Failure(
                BackupFailureText.Restore + "That backup was never verified, so restoring it would prove nothing.");

        try
        {
            var result = await _gateway.RehearseAsync(record.FilePath, cancellationToken);

            if (!result.DatabaseDropped)
                return await FailAsync(record, actorUserId,
                    BackupFailureText.Restore + "The restored copy could not be dropped, so the scratch database "
                    + result.TargetDatabase + " is still on the server.", cancellationToken);

            var dto = new RestoreRehearsalDto(
                record.Id,
                record.FilePath,
                result.TargetDatabase,
                (int)Math.Round(result.RestoreDuration.TotalMilliseconds),
                result.MigrationCount,
                result.LatestMigration,
                result.ProductRows,
                result.MigrationCount == result.LiveMigrationCount,
                _time.GetUtcNow());

            Audit(actorUserId, "Backup.RehearsalSucceeded", record.Id, JsonSerializer.Serialize(new
            {
                dto.TargetDatabase,
                dto.RestoreMilliseconds,
                dto.MigrationCount,
                dto.ProductRows,
                dto.SchemaMatchesLive
            }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<RestoreRehearsalDto>.Success(dto);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A rehearsal stopped by a shutdown is not a rehearsal that failed on its own merits.
            throw;
        }
        catch (Exception exception)
        {
            return await FailAsync(record, actorUserId, BackupFailureText.Describe(exception), cancellationToken);
        }
    }

    private async Task<Result<RestoreRehearsalDto>> FailAsync(
        BackupRecord record, Guid? actorUserId, string error, CancellationToken cancellationToken)
    {
        Audit(actorUserId, "Backup.RehearsalFailed", record.Id,
            JsonSerializer.Serialize(new { record.FilePath, error }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<RestoreRehearsalDto>.Failure(error);
    }

    private void Audit(Guid? actorUserId, string action, Guid backupId, string details)
    {
        if (actorUserId is { } actor)
            _audit.Record(actor, action, "BackupRecord", backupId.ToString(), details);
        else
            _systemAudit?.Record(action, "BackupRecord", backupId.ToString(), details);
    }
}

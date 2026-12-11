namespace GHOST.Domain.Entities;

public enum BackupType
{
    Manual = 1,
    Scheduled = 2,
    ShiftClose = 3
}

public enum BackupStatus
{
    Succeeded = 1,
    Failed = 2
}

/// <summary>Result of one backup attempt (SRS FR-81). A succeeded backup is also restore-verified.</summary>
public sealed class BackupRecord
{
    public const int MaxPathLength = 500;
    public const int MaxErrorLength = 1000;

    public Guid Id { get; private set; }

    public BackupType Type { get; private set; }

    public BackupStatus Status { get; private set; }

    public string? FilePath { get; private set; }

    public long? SizeBytes { get; private set; }

    public string? Error { get; private set; }

    public Guid? RequestedById { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Set when RESTORE VERIFYONLY succeeded on the file.</summary>
    public DateTimeOffset? VerifiedAt { get; private set; }

    /// <summary>Set when the retention policy removed the file.</summary>
    public DateTimeOffset? PrunedAt { get; private set; }

    /// <summary>How long BACKUP DATABASE itself took. Measured on its own so a slow copy or a slow verify never hides it.</summary>
    public int? BackupDurationMs { get; private set; }

    /// <summary>How long RESTORE VERIFYONLY took. Null when the backup never reached verification.</summary>
    public int? VerifyDurationMs { get; private set; }

    /// <summary>Set when a verified copy reached the external drive.</summary>
    public DateTimeOffset? ExternalCopiedAt { get; private set; }

    /// <summary>Why the external copy did not happen. Null when it succeeded or is not configured.</summary>
    public string? ExternalCopyError { get; private set; }

    public void MarkExternalCopied(DateTimeOffset at)
    {
        ExternalCopiedAt = at;
        ExternalCopyError = null;
    }

    public void MarkExternalCopyFailed(string error)
        => ExternalCopyError = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;

    private BackupRecord()
    {
    }

    public static BackupRecord Succeeded(
        BackupType type, string filePath, long? sizeBytes, Guid? requestedById, DateTimeOffset createdAt, DateTimeOffset verifiedAt,
        int? backupDurationMs = null, int? verifyDurationMs = null)
        => new()
        {
            Id = Guid.NewGuid(),
            Type = type,
            Status = BackupStatus.Succeeded,
            FilePath = filePath,
            SizeBytes = sizeBytes,
            RequestedById = requestedById,
            CreatedAt = createdAt,
            VerifiedAt = verifiedAt,
            BackupDurationMs = backupDurationMs,
            VerifyDurationMs = verifyDurationMs
        };

    public static BackupRecord Failed(
        BackupType type, string? filePath, string error, Guid? requestedById, DateTimeOffset createdAt,
        int? backupDurationMs = null)
        => new()
        {
            Id = Guid.NewGuid(),
            Type = type,
            Status = BackupStatus.Failed,
            FilePath = filePath,
            Error = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error,
            RequestedById = requestedById,
            CreatedAt = createdAt,
            BackupDurationMs = backupDurationMs
        };

    public void MarkPruned(DateTimeOffset now) => PrunedAt = now;
}

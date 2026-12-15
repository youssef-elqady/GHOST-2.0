using System.Data;
using System.Diagnostics;
using System.Text.RegularExpressions;
using GHOST.Application.Backup;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// The restore rehearsal, on the real server: RESTORE a GHOST backup into a brand-new database whose name says it is a
/// scratch restore, prove the copy opens and carries the venue's schema, then drop it.
///
/// Nothing here can touch the venue database: the backup is only read, the restore target is always a new
/// GHOST_SCRATCH_RESTORE_* database, an existing target is refused instead of replaced, and the target is dropped in a
/// path that runs even when the restore fails or the request is cancelled. The login needs CREATE DATABASE for this and
/// for nothing else; when it is missing, the failure comes back as the permission it is.
/// </summary>
public sealed partial class SqlServerRestoreRehearsalGateway : IRestoreRehearsalGateway
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(30);

    private readonly GHOSTDbContext _db;
    private readonly TimeProvider _time;

    public SqlServerRestoreRehearsalGateway(GHOSTDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    /// <summary>The only names this gateway will create or drop.</summary>
    [GeneratedRegex("^GHOST_SCRATCH_RESTORE_[A-Za-z0-9_]{1,40}$")]
    private static partial Regex ScratchNamePattern();

    [GeneratedRegex("^[A-Za-z0-9_\\-]{1,128}$")]
    private static partial Regex DatabaseNamePattern();

    public static string TargetNameFor(DateTimeOffset at)
        => "GHOST_SCRATCH_RESTORE_" + at.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture)
           + "_" + Guid.NewGuid().ToString("N")[..4];

    public async Task<RestoreRehearsalResult> RehearseAsync(string backupFilePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath))
            throw new InvalidOperationException(BackupFailureText.Restore + "No backup file was given to restore.");

        var settings = new SqlConnectionStringBuilder(_db.Database.GetConnectionString());
        var live = settings.InitialCatalog;
        if (string.IsNullOrWhiteSpace(live) || !DatabaseNamePattern().IsMatch(live))
            throw new InvalidOperationException(
                BackupFailureText.Restore + "The database name in the connection string is not usable for a rehearsal.");

        var target = TargetNameFor(_time.GetLocalNow());
        if (!ScratchNamePattern().IsMatch(target) || string.Equals(target, live, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                BackupFailureText.Restore + $"'{target}' is not an allowed scratch database name.");

        // master is where CREATE DATABASE and RESTORE live; the venue database itself is only read for its own facts.
        var master = new SqlConnectionStringBuilder(settings.ConnectionString)
        {
            InitialCatalog = "master",
            Pooling = false
        }.ConnectionString;

        // The venue's login gets db_owner on the GHOST database, which covers backups but not creating one. Asking the
        // server first means the admin is told which grant is missing instead of watching a restore fail partway through.
        if (await CanCreateDatabaseAsync(master, cancellationToken) is false)
            throw new InvalidOperationException(
                BackupFailureText.Permission + "CREATE DATABASE — this login has no CREATE ANY DATABASE permission on "
                + "the server, so a scratch database cannot be created for the rehearsal.");

        if (await DatabaseIdAsync(master, target, cancellationToken) is not null)
            throw new InvalidOperationException(
                BackupFailureText.Restore + $"'{target}' already exists, so nothing was restored over it.");

        var dataDirectory = await DataDirectoryAsync(master, live, cancellationToken);
        var moves = await FileMovesAsync(master, backupFilePath, target, dataDirectory, cancellationToken);
        var liveMigrations = await MigrationCountAsync(settings.ConnectionString, cancellationToken);

        var started = Stopwatch.GetTimestamp();
        RestoreRehearsalResult? result = null;
        Exception? failure = null;
        try
        {
            await RestoreAsync(master, target, backupFilePath, moves, cancellationToken);
            var duration = Stopwatch.GetElapsedTime(started);

            var restored = new SqlConnectionStringBuilder(settings.ConnectionString)
            {
                InitialCatalog = target,
                Pooling = false
            }.ConnectionString;

            var (migrationCount, latest) = await MigrationsAsync(restored, cancellationToken);
            if (migrationCount == 0)
                throw new InvalidOperationException(
                    BackupFailureText.File + " The restored copy has no migration history, so it is not a GHOST database.");

            var products = await ScalarIntAsync(restored, "SELECT COUNT(*) FROM dbo.Products", cancellationToken);

            // DBCC is the server saying the restored file is structurally sound, not just open.
            await ExecuteAsync(master, $"DBCC CHECKDB([{target}]) WITH NO_INFOMSGS, PHYSICAL_ONLY", cancellationToken);

            result = new RestoreRehearsalResult(target, duration, migrationCount, latest, products, liveMigrations, false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        // Cleanup never takes the request's cancellation token: a cancelled rehearsal must still not leave a database behind.
        var dropped = await TryDropAsync(master, target, CancellationToken.None);

        if (failure is not null)
        {
            if (dropped) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException(
                BackupFailureText.Restore + $"The rehearsal failed and the scratch database {target} could not be dropped, "
                + "so it is still on the server. Drop it before running another rehearsal.", failure);
        }

        return result! with { DatabaseDropped = dropped };
    }

    /// <summary>
    /// True when the server says this login may create a database, false when it says it may not, and null when the server
    /// did not answer. Only a definite no stops the rehearsal: an unreadable answer must not turn a working server into a
    /// refused one.
    /// </summary>
    private static async Task<bool?> CanCreateDatabaseAsync(string master, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(master);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT HAS_PERMS_BY_NAME(NULL, NULL, 'CREATE ANY DATABASE')";
            var value = await command.ExecuteScalarAsync(cancellationToken);
            if (value is null or DBNull) return null;
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) == 1;
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<string?> DatabaseIdAsync(string master, string name, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name)";
        command.Parameters.AddWithValue("@name", name);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Where the server itself puts its files: the only folder guaranteed writable by its service account.</summary>
    private static async Task<string> DataDirectoryAsync(string master, string liveDatabase, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(cancellationToken);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))";
            if (await command.ExecuteScalarAsync(cancellationToken) is string { Length: > 0 } path)
                return path;
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT TOP 1 physical_name FROM sys.master_files WHERE database_id = DB_ID(@name) AND type = 0";
            command.Parameters.AddWithValue("@name", liveDatabase);
            if (await command.ExecuteScalarAsync(cancellationToken) is string physical
                && Path.GetDirectoryName(physical) is { Length: > 0 } directory)
                return directory + Path.DirectorySeparatorChar;
        }

        throw new InvalidOperationException(
            BackupFailureText.Restore + "The server did not report a data directory to restore into.");
    }

    /// <summary>Reads the file's logical names so the restored copy gets its own files, never the source's.</summary>
    private static async Task<IReadOnlyList<string>> FileMovesAsync(
        string master, string backupFilePath, string target, string dataDirectory, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        command.CommandText = "RESTORE FILELISTONLY FROM DISK = @path";
        command.Parameters.AddWithValue("@path", backupFilePath);

        var moves = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var logical = reader.GetString(reader.GetOrdinal("LogicalName"));
            var type = reader.GetString(reader.GetOrdinal("Type"));
            var extension = type == "L" ? "ldf" : "mdf";
            var file = Path.Combine(dataDirectory, $"{target}_{moves.Count}.{extension}");
            moves.Add($"MOVE N'{logical.Replace("'", "''")}' TO N'{file.Replace("'", "''")}'");
        }

        if (moves.Count == 0)
            throw new InvalidOperationException(
                BackupFailureText.File + " The file contains no database files, so it is not a backup of this database.");

        return moves;
    }

    private static async Task RestoreAsync(
        string master, string target, string backupFilePath, IReadOnlyList<string> moves, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        // No REPLACE: a target that appeared between the check and here is an error, never an overwrite.
        // S2077 suppressed deliberately: target is allowlisted by ScratchNamePattern (^GHOST_SCRATCH_RESTORE_[A-Za-z0-9_]{1,40}$)
        // and can never carry a closing bracket, the backup path travels as a parameter, and T-SQL cannot
        // parameterize a database identifier. Reviewed 2026-12-15; see docs/rehearsal/SONAR-DECISIONS-AR.md.
        command.CommandText =
            $"RESTORE DATABASE [{target}] FROM DISK = @path WITH {string.Join(", ", moves)}, CHECKSUM, RECOVERY"; // NOSONAR
        command.Parameters.AddWithValue("@path", backupFilePath);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<(int Count, string? Latest)> MigrationsAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "IF OBJECT_ID('dbo.__EFMigrationsHistory') IS NULL SELECT CAST(0 AS int), CAST(NULL AS nvarchar(200)); "
            + "ELSE SELECT COUNT(*), MAX(MigrationId) FROM dbo.__EFMigrationsHistory";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return (0, null);
        var count = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
        var latest = reader.IsDBNull(1) ? null : reader.GetString(1);
        return (count, latest);
    }

    private static async Task<int> MigrationCountAsync(string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            return (await MigrationsAsync(connectionString, cancellationToken)).Count;
        }
        catch (SqlException)
        {
            // A venue database that was never migrated has no history table; that is not the rehearsal's failure.
            return 0;
        }
    }

    private static async Task<int> ScalarIntAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? 0 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Drops the scratch database and reports whether it is really gone. Retried once, because a connection the server has
    /// not finished tearing down is the usual reason a first drop fails.
    /// </summary>
    private static async Task<bool> TryDropAsync(string master, string target, CancellationToken cancellationToken)
    {
        // The name came from TargetNameFor and is checked against the scratch pattern there; this is the last refusal
        // before a DROP DATABASE, so it is checked again rather than trusted.
        if (!ScratchNamePattern().IsMatch(target))
            return false;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await using var connection = new SqlConnection(master);
                await connection.OpenAsync(cancellationToken);
                if (await DatabaseIdAsync(master, target, cancellationToken) is null) return true;

                await using var command = connection.CreateCommand();
                command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
                // S2077 suppressed deliberately: target passed ScratchNamePattern at entry and is refused when it
                // equals the live database; no ']' can survive that pattern. T-SQL cannot parameterize an identifier.
                command.CommandText =
                    $"IF DB_ID(@name) IS NOT NULL BEGIN ALTER DATABASE [{target}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; "
                    + $"DROP DATABASE [{target}]; END"; // NOSONAR
                command.Parameters.AddWithValue("@name", target);
                await command.ExecuteNonQueryAsync(cancellationToken);

                if (await DatabaseIdAsync(master, target, cancellationToken) is null) return true;
            }
            catch (Exception exception) when (exception is SqlException or InvalidOperationException or IOException)
            {
                // Try once more: a busy connection usually clears in a moment.
            }

            try
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }
}

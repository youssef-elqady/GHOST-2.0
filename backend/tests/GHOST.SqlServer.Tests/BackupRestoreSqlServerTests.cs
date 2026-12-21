using System.Globalization;
using GHOST.Application.Backup;
using GHOST.Application.Common.Result;
using GHOST.Application.Reports;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The release condition for Backup and Restore: a real backup, a real restore, and proof that the restored database is
/// one the venue can operate on. Nothing here is mocked: BACKUP DATABASE, RESTORE VERIFYONLY and RESTORE DATABASE run on
/// the SQL Server itself, and the restored copy is then traded on with the product's own handlers and read with the
/// product's own report queries.
///
/// The restored copy is always a NEW database named from the scratch database (see <see cref="RestoreTarget"/>), never
/// REPLACE, and it is dropped at the end of the test. The scratch database is only read.
/// </summary>
public sealed class BackupRestoreSqlServerTests : IAsyncLifetime
{
    // The venue allows one open shift and one open business day per database, so these scenarios run one at a time.
    public Task InitializeAsync() => ScratchDb.EnterAsync();

    public async Task DisposeAsync() => await ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task SC_BK_01_a_real_backup_restores_into_a_database_the_venue_can_operate_on()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, price: 25m, stock: 10m);

        var source = ScratchDb.ConnectionString;
        var master = MasterConnectionString(source);

        // 1. The venue trades: one cash sale of two units, so the backup has money and stock movement in it.
        var beforeBackupSale = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
            shiftId, staff, false, new[] { new SaleLineInput(productId, 2) }, null, null, "bk1-" + Guid.NewGuid()));
        Assert.True(beforeBackupSale.IsSuccess, beforeBackupSale.Error);

        var shiftBefore = await ShiftRowAsync(source, shiftId);
        var invoiceSequenceBefore = await SequenceValueAsync(source, SqlSequence.InvoiceNumbers);
        var migrationsBefore = await MigrationsAsync(source);

        // 2. A real backup through the product's own handler: BACKUP DATABASE ... WITH CHECKSUM, then RESTORE VERIFYONLY.
        var dataPath = await ServerDataPathAsync(master, source);
        var backupFile = Path.Combine(dataPath, $"GHOST_proof_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..8]}.bak");
        Guid backupRecordId;
        await using (var db = ScratchDb.NewContext())
        {
            var handler = new BackupHandler(
                new BackupRepository(db), new SqlServerBackupGateway(db), new UnitOfWork(db), new AuditTrail(db),
                TimeProvider.System, new BackupOptions(dataPath, 7), driveGuard: null, new SystemAuditTrail(db));

            var backup = await handler.RunAsync(BackupType.Manual, admin);
            Assert.True(backup.IsSuccess, backup.Error);
            backupRecordId = backup.Value!.Id;
            backupFile = backup.Value.FilePath!;
        }

        // The record the admin sees is a verified backup, not just "a file was written".
        await using (var db = ScratchDb.NewContext())
        {
            var record = await db.BackupRecords.AsNoTracking().SingleAsync(r => r.Id == backupRecordId);
            Assert.Equal(BackupStatus.Succeeded, record.Status);
            Assert.NotNull(record.VerifiedAt);
            Assert.Equal(backupFile, record.FilePath);
        }

        // 3. A real restore into a NEW database, with MOVE so the source files are never touched.
        var target = RestoreTarget.NameFor(new SqlConnectionStringBuilder(source).InitialCatalog);
        await RestoreAsync(master, target, backupFile, dataPath);
        try
        {
            var restored = RestoreTarget.ConnectionStringFor(target, source);

            // 4. The restored copy IS this database: same schema version, same invoice sequence, same shift figures.
            // Note (20 Dec 2026): this count is read before the backup and compared after the restore, so it also fails if
            // another class in this assembly applies migrations to the shared test database while this test is running.
            // It failed that way once on a head that carries no migration at all; the number is the race, not the schema.
            Assert.Equal(migrationsBefore, await MigrationsAsync(restored));
            Assert.Equal(invoiceSequenceBefore, await SequenceValueAsync(restored, SqlSequence.InvoiceNumbers));

            var shiftRestored = await ShiftRowAsync(restored, shiftId);
            Assert.Equal(shiftBefore.Status, shiftRestored.Status);
            Assert.Equal(shiftBefore.OpeningCash, shiftRestored.OpeningCash);
            Assert.Equal(shiftBefore.SalesCash, shiftRestored.SalesCash);
            Assert.Equal(shiftBefore.ExpectedCash, shiftRestored.ExpectedCash);
            Assert.True(shiftRestored.SalesCash > 0m, "the sale made before the backup must be in the restored copy");

            // 5. The venue can operate on it: a sale on the restored shift takes the next invoice number and moves
            //    stock, the cash drawer and the audit trail, all through the product's own checkout.
            var afterRestoreSale = await SellAsync(restored, shiftId, staff, productId, 1m, "bk1-restored-" + Guid.NewGuid());
            Assert.True(afterRestoreSale.IsSuccess, afterRestoreSale.Error);
            Assert.NotEqual(beforeBackupSale.Value!.InvoiceNumber, afterRestoreSale.Value!.InvoiceNumber);

            var shiftAfterSale = await ShiftRowAsync(restored, shiftId);
            Assert.Equal(shiftRestored.SalesCash + afterRestoreSale.Value.Total, shiftAfterSale.SalesCash);
            Assert.Equal(shiftRestored.ExpectedCash + afterRestoreSale.Value.Total, shiftAfterSale.ExpectedCash);

            await using (var check = RestoredContext(restored))
            {
                // 10 seeded - 2 before the backup - 1 after the restore.
                Assert.Equal(7m, await check.Products.Where(p => p.Id == productId)
                    .Select(p => p.StockQuantity).SingleAsync());
                Assert.Equal(2, await check.Sales.CountAsync(s => s.ShiftId == shiftId));
                Assert.Equal(1, await check.CashTransactions.CountAsync(c =>
                    c.ShiftId == shiftId && c.Type == CashTransactionType.SaleCash && c.Amount == afterRestoreSale.Value.Total));
            }

            // 6. And none of that reached the live database: the restored copy is a separate database.
            await using (var live = ScratchDb.NewContext())
            {
                Assert.Equal(1, await live.Sales.CountAsync(s => s.ShiftId == shiftId));
                Assert.Equal(8m, await live.Products.Where(p => p.Id == productId)
                    .Select(p => p.StockQuantity).SingleAsync());
            }
        }
        finally
        {
            await DropRestoreTargetAsync(master, target);
        }
    }

    [ScratchFact]
    public async Task SC_BK_02_verification_asks_the_server_and_refuses_a_file_that_is_not_a_backup()
    {
        var master = MasterConnectionString(ScratchDb.ConnectionString);
        var dataPath = await ServerDataPathAsync(master, ScratchDb.ConnectionString);
        var missing = Path.Combine(dataPath, $"GHOST_not_a_backup_{Guid.NewGuid():N}.bak");

        await using var db = ScratchDb.NewContext();
        var gateway = new SqlServerBackupGateway(db);

        // RESTORE VERIFYONLY is a real server check: a file that is not there fails, so a backup is never recorded as
        // verified because the file happens to exist.
        await Assert.ThrowsAnyAsync<SqlException>(() => gateway.VerifyAsync(missing));
    }

    [ScratchFact]
    public async Task SC_BK_03_the_rehearsal_restores_a_real_backup_proves_it_and_drops_the_copy()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, price: 20m, stock: 6m);
        var sale = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
            shiftId, staff, false, new[] { new SaleLineInput(productId, 1) }, null, null, "bk3-" + Guid.NewGuid()));
        Assert.True(sale.IsSuccess, sale.Error);

        var source = ScratchDb.ConnectionString;
        var master = MasterConnectionString(source);
        var dataPath = await ServerDataPathAsync(master, source);

        // A real backup, written and verified by the product itself.
        string backupFile;
        await using (var db = ScratchDb.NewContext())
        {
            var handler = new BackupHandler(
                new BackupRepository(db), new SqlServerBackupGateway(db), new UnitOfWork(db), new AuditTrail(db),
                TimeProvider.System, new BackupOptions(dataPath, 7), driveGuard: null, new SystemAuditTrail(db));
            var backup = await handler.RunAsync(BackupType.Manual, admin);
            Assert.True(backup.IsSuccess, backup.Error);
            backupFile = backup.Value!.FilePath!;
        }

        var migrationsBefore = await MigrationsAsync(source);
        var productsBefore = await ProductCountAsync(source);

        RestoreRehearsalResult result;
        await using (var db = ScratchDb.NewContext())
        {
            var gateway = new SqlServerRestoreRehearsalGateway(db, TimeProvider.System);
            result = await gateway.RehearseAsync(backupFile);
        }

        // The copy is this database: same schema, same rows, opened and checked by the server.
        Assert.StartsWith("GHOST_SCRATCH_RESTORE_", result.TargetDatabase);
        Assert.Equal(migrationsBefore, result.MigrationCount);
        Assert.NotNull(result.LatestMigration);
        Assert.Equal(productsBefore, result.ProductRows);
        Assert.True(result.RestoreDuration > TimeSpan.Zero, "the rehearsal must time the restore it ran");

        // And it is gone: a rehearsal that leaves a copy behind is not a rehearsal.
        Assert.True(result.DatabaseDropped, "the rehearsal must drop its own copy");
        Assert.Null(await DatabaseIdAsync(master, result.TargetDatabase));
        Assert.Equal(0, await ScratchRestoreCountAsync(master));

        // The venue database was only read: its sale count and shift figures did not move.
        await using (var live = ScratchDb.NewContext())
        {
            Assert.Equal(1, await live.Sales.CountAsync(s => s.ShiftId == shiftId));
        }
    }

    [ScratchFact]
    public async Task SC_BK_04_a_file_that_is_not_a_backup_fails_and_leaves_no_copy_behind()
    {
        var master = MasterConnectionString(ScratchDb.ConnectionString);
        var dataPath = await ServerDataPathAsync(master, ScratchDb.ConnectionString);

        // A real file with real garbage, in a folder the server can read. When the server is a container its data
        // directory does not exist on the runner, so CI mounts one shared folder at the same absolute path on both sides
        // and names it here. Without that setting the server's own data directory is used, which is where a local run
        // shares its file system with the server.
        var shareDirectory = Environment.GetEnvironmentVariable("GHOST_SQL_SHARE_DIR");
        if (string.IsNullOrWhiteSpace(shareDirectory)) shareDirectory = dataPath;
        Directory.CreateDirectory(shareDirectory);

        var notBackup = Path.Combine(shareDirectory, $"GHOST_not_a_backup_{Guid.NewGuid():N}.bak");
        await File.WriteAllTextAsync(notBackup, "this is not a backup");

        try
        {
            await using var db = ScratchDb.NewContext();
            var gateway = new SqlServerRestoreRehearsalGateway(db, TimeProvider.System);

            var failure = await Assert.ThrowsAnyAsync<SqlException>(() => gateway.RehearseAsync(notBackup));

            // The server has to have READ the file. A server that could not open it (wrong mount, wrong permissions)
            // would fail here too, and that would prove nothing about a bad backup, so it is not accepted as a pass.
            Assert.DoesNotContain("Cannot open backup device", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Operating system error 2", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Operating system error 3", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Operating system error 5", failure.Message, StringComparison.OrdinalIgnoreCase);

            Assert.Equal(0, await ScratchRestoreCountAsync(master));
        }
        finally
        {
            File.Delete(notBackup);
        }
    }

    private static async Task<string?> DatabaseIdAsync(string masterConnectionString, string name)
    {
        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name)";
        command.Parameters.AddWithValue("@name", name);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Every database the rehearsal could have left behind, wherever it was created.</summary>
    private static async Task<int> ScratchRestoreCountAsync(string masterConnectionString)
    {
        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name LIKE 'GHOST[_]SCRATCH[_]RESTORE[_]%'";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<int> ProductCountAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbo.Products";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static GHOSTDbContext RestoredContext(string connectionString)
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseSqlServer(connectionString).Options);

    private static string MasterConnectionString(string connectionString)
        => new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString;

    private static async Task<Result<SaleDto>> SellAsync(
        string connectionString, Guid shiftId, Guid staff, Guid productId, decimal quantity, string key)
    {
        await using var db = RestoredContext(connectionString);
        var handler = new SaleHandler(
            new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
            new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), writeTransaction: new SqlWriteTransaction(db));
        return await handler.CheckoutCashAsync(
            new CheckoutCommand(shiftId, staff, false, new[] { new SaleLineInput(productId, quantity) }, null, null, key));
    }

    /// <summary>The cashier's own report for that shift, read from the database named in the connection string.</summary>
    private static async Task<ShiftReportRow> ShiftRowAsync(string connectionString, Guid shiftId)
    {
        await using var db = RestoredContext(connectionString);
        var rows = await new ReportQueries(db)
            .GetShiftReportAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return rows.Single(r => r.ShiftId == shiftId);
    }

    private static async Task<int> MigrationsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<long> SequenceValueAsync(string connectionString, string sequence)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONVERT(bigint, current_value) FROM sys.sequences WHERE name = @name";
        command.Parameters.AddWithValue("@name", sequence);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Where SQL Server itself writes its files: the only folder guaranteed writable by the service account.</summary>
    private static async Task<string> ServerDataPathAsync(string masterConnectionString, string databaseConnectionString)
    {
        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))";
            if (await command.ExecuteScalarAsync() is string { Length: > 0 } path)
                return path;
        }

        var database = new SqlConnectionStringBuilder(databaseConnectionString).InitialCatalog;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT TOP 1 physical_name FROM sys.master_files WHERE database_id = DB_ID(@name) AND type = 0";
            command.Parameters.AddWithValue("@name", database);
            if (await command.ExecuteScalarAsync() is string physical && Path.GetDirectoryName(physical) is { Length: > 0 } directory)
                return directory + Path.DirectorySeparatorChar;
        }

        throw new InvalidOperationException("The server did not report a data directory to write the backup into.");
    }

    /// <summary>
    /// RESTORE DATABASE from the backup into a new database, moving every file so the source files are never overwritten.
    /// No REPLACE: a target that already exists is refused before anything is restored.
    /// </summary>
    private static async Task RestoreAsync(string masterConnectionString, string target, string backupFile, string dataPath)
    {
        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();

        await using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT DB_ID(@name)";
            exists.Parameters.AddWithValue("@name", target);
            if (await exists.ExecuteScalarAsync() is not (null or DBNull))
                throw new InvalidOperationException($"The restore target '{target}' already exists. Refusing to restore over it.");
        }

        var moves = new List<string>();
        await using (var files = connection.CreateCommand())
        {
            files.CommandText = "RESTORE FILELISTONLY FROM DISK = @path";
            files.Parameters.AddWithValue("@path", backupFile);
            await using var reader = await files.ExecuteReaderAsync();
            var index = 0;
            while (await reader.ReadAsync())
            {
                var logical = reader.GetString(reader.GetOrdinal("LogicalName"));
                var type = reader.GetString(reader.GetOrdinal("Type"));
                var extension = type == "L" ? "ldf" : "mdf";
                var file = Path.Combine(dataPath, $"{target}_{index++}.{extension}");
                moves.Add($"MOVE N'{logical.Replace("'", "''")}' TO N'{file.Replace("'", "''")}'");
            }
        }

        if (moves.Count == 0)
            throw new InvalidOperationException("The backup file contains no database files.");

        await using (var restore = connection.CreateCommand())
        {
            restore.CommandTimeout = 600;
            restore.CommandText = $"RESTORE DATABASE [{target}] FROM DISK = @path WITH {string.Join(", ", moves)}, RECOVERY";
            restore.Parameters.AddWithValue("@path", backupFile);
            await restore.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Drops the database this test created, and only a name that still says it is a restore target.</summary>
    private static async Task DropRestoreTargetAsync(string masterConnectionString, string target)
    {
        RestoreTarget.AssertIsRestoreTarget(target, new SqlConnectionStringBuilder(ScratchDb.ConnectionString).InitialCatalog);

        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 600;
        command.CommandText =
            $"IF DB_ID(@name) IS NOT NULL BEGIN ALTER DATABASE [{target}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{target}]; END";
        command.Parameters.AddWithValue("@name", target);
        await command.ExecuteNonQueryAsync();
    }
}

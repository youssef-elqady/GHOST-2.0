# GHOST Backup and Disaster Recovery

## Policy (owner decisions)
Daily backup, backup on every shift close, copy to external drive, keep 7 or more, a real restore test.

## Implementation
- `BackupHandler` writes a full backup with CHECKSUM and records BackupRecords. Runs in the background after shift close; failure never blocks close (`BusinessDaysController` fires it and does not await it; `ShiftCloseBackupTrigger` never throws, and its tests cover a backup that fails, that cannot start, and that cannot reach the external drive).
- The two halves are timed apart: `BackupRecords.BackupDurationMs` is BACKUP DATABASE, `VerifyDurationMs` is RESTORE VERIFYONLY. A failed backup keeps the time it did take and no verification time. The admin's backup table shows both.
- Failures carry a code first so the screen can explain them in Arabic and never shows the server's English: `BACKUP_PERMISSION:` (BACKUP DATABASE / BACKUP LOG / CREATE DATABASE / RESTORE DATABASE), `BACKUP_FOLDER:` (SQL Server cannot write the folder), `BACKUP_FILE:` (not a usable backup), `RESTORE_TARGET:` (the rehearsal refused or left something behind), `SAME_VOLUME:` (the "external" copy is on the backup disk). The server's own text stays after the code for the log. Mapping: `frontend/lib/labels.ts` `backupNoteLabel`.
- `ExternalDriveGuard`: checks the marker file (Backup:ExternalDriveMarker) and id (Backup:ExternalDriveId), presence and writability, never creates the drive root. Drive letter alone is never trusted. It now also refuses a destination on the same volume as the backup folder (volume serial when readable, otherwise the roots when they are Windows drive-letter or share roots): a copy on the same disk does not survive that disk failing. Create the marker with deploy/windows/New-BackupDriveMarker.ps1.
- Failures: audited as System, alert types BackupFailed, ExternalBackupFailed. External copy is marked successful only after verification.

## Restore rehearsal (in product, Admin only)
`POST /api/backups/rehearsal` (`RestoreRehearsalHandler` + `SqlServerRestoreRehearsalGateway`), optionally `?backupId=`:
1. Takes the newest live verified backup GHOST recorded, or the named one. A backup that is not succeeded, not verified, pruned, or has no file is refused, so no arbitrary file can be restored.
2. Creates a NEW database named `GHOST_SCRATCH_RESTORE_<yyyyMMdd_HHmmss>_<4 hex>`; refuses a name that exists and never uses REPLACE.
3. `RESTORE DATABASE ... WITH MOVE ..., CHECKSUM, RECOVERY` into the server's default data directory, so the source files are never touched.
4. Proves the copy: migration count and latest migration, `Products` row count, and `DBCC CHECKDB([target]) WITH NO_INFOMSGS, PHYSICAL_ONLY`.
5. Drops it (`SINGLE_USER WITH ROLLBACK IMMEDIATE`), retries once, and checks `DB_ID` is gone. Cleanup runs on cancellation too.
A rehearsal that cannot drop its copy is reported as a failure naming the database, never as a success. The venue database is only read. Audited as `Backup.RehearsalSucceeded` / `Backup.RehearsalFailed`.

**Permissions.** The login GHOST runs as needs `BACKUP DATABASE` for backups and `CREATE DATABASE` for the rehearsal; neither is granted by code, and this work does not widen the app's runtime login. Youssef's Dec 8 screenshot (`CREATE DATABASE permission denied in database 'master'`) is exactly the rehearsal's missing permission, now reported as `BACKUP_PERMISSION:CREATE DATABASE` and shown in Arabic.

**Where it has run.** Unit and frontend tests here; the real SQL Server tests `SC_BK_01` (backup, restore into a new database, trade on the copy), `SC_BK_03` (the rehearsal restores, proves, drops, venue database unchanged) and `SC_BK_04` (a file that is not a backup fails and leaves nothing behind) run only in CI. Nothing has run on the venue machine, and the live trial needs his approval first.

## Restore test outside the product
scripts/scratch-db/Test-BackupRestore.ps1: prints edition and recovery model, BACKUP WITH CHECKSUM, RESTORE VERIFYONLY, RESTORE into a NEW scratch DB (no REPLACE), compares row counts. Status: script written, NOT run. BACKUP_RESTORE_OK = UNKNOWN (counts as FALSE).

## SQL edition and log backups
Edition is not yet known. SQL Server Express has no SQL Agent: use Windows Task Scheduler for the daily backup. Log backups are needed only if the recovery model is FULL; if it is SIMPLE (typical for Express default on new DBs, check output of the restore script) they are not possible or needed. Recommendation after the owner runs the script: SIMPLE plus frequent full backups loses at most the time since last backup; FULL plus log backups every 15 minutes limits loss to 15 minutes. Decision pending the edition and recovery model output.

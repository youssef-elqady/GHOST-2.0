<# Proves a backup can actually be restored, without touching the live database.
   It restores the newest backup (or -BackupFile) into a scratch database, compares what came back with the live database,
   then drops the scratch database. The live database is only ever read.

   Safety, because this script drops a database twice:
   * the scratch name must contain "RestoreTest" and must not be the live database name. Anything else is refused before
     the first connection is opened.
   * the live database is never written to and never dropped.
   Run it once a month, and after any change to the backup settings. #>
param(
  [string]$BackupFile,
  [string]$Server,                      # empty: find the SQL Server the installer used, or the only one on this PC
  [string]$DatabaseName = 'GHOST',
  [string]$ScratchDatabase = 'GHOST_RestoreTest',
  [string]$BackupDir = 'C:\GHOST\backups'
)
$ErrorActionPreference = 'Stop'
$failed = $false
function Say($m, $ok = $null) {
  if ($null -eq $ok) { Write-Host $m }
  elseif ($ok) { Write-Host "OK    $m" -ForegroundColor Green }
  else { Write-Host "FAIL  $m" -ForegroundColor Red; $script:failed = $true }
}
function Sql($db, $text) {
  $cn = New-Object System.Data.SqlClient.SqlConnection "Server=$Server;Database=$db;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=30"
  $cn.Open()
  try { $c = $cn.CreateCommand(); $c.CommandText = $text; $c.CommandTimeout = 600; return $c.ExecuteScalar() } finally { $cn.Close() }
}

# The scratch database is dropped below, so its name is checked before anything connects to the server. A name that is the
# live database, or that does not say "RestoreTest", is refused: this is the only thing between a typo and DROP DATABASE
# on the shop's real data (reviewer #1, round 13).
function Assert-ScratchDatabaseName([string]$Name, [string]$LiveName) {
  if ([string]::IsNullOrWhiteSpace($Name)) { throw 'The scratch database name is empty.' }
  if ($Name -notmatch '^[A-Za-z0-9_]{1,40}$') { throw "The scratch database name '$Name' may contain only letters, digits and underscore." }
  if ($Name -ieq $LiveName) { throw "The scratch database name '$Name' is the live database '$LiveName'. Refusing to drop the live database." }
  if ($Name -notlike '*RestoreTest*') { throw "The scratch database name '$Name' must contain 'RestoreTest', so this script can never drop a real database." }
}

try { Assert-ScratchDatabaseName -Name $ScratchDatabase -LiveName $DatabaseName }
catch { Say $_.Exception.Message $false; exit 1 }

# Decides whether a row count from the restored copy is believable next to the live database's count. It is a function of
# its own so it can be tested without a SQL Server (scripts\release\tests\Test-RestoreGuard.ps1): "the query ran" is not
# a result, and before round 13 the test was "$n -ge 0", which every count passes, including zero.
function Test-RowCount([string]$Table, $Restored, $Live) {
  if ($null -eq $Restored) { return [pscustomobject]@{ Ok = $false; Message = "$Table could not be counted in the restored copy." } }
  if ($null -eq $Live) { return [pscustomobject]@{ Ok = ($Restored -gt 0); Message = "$Table rows in the restored copy: $Restored (the live database could not be counted, so this is not compared)" } }
  if ($Restored -gt $Live) { return [pscustomobject]@{ Ok = $false; Message = "$Table rows in the restored copy: $Restored, more than the live database's $Live. This file is not a backup of this database." } }
  if ($Live -gt 0 -and $Restored -eq 0) { return [pscustomobject]@{ Ok = $false; Message = "$Table rows in the restored copy: 0, but the live database has $Live. The backup is empty." } }
  return [pscustomobject]@{ Ok = $true; Message = "$Table rows in the restored copy: $Restored (live now: $Live)" }
}

if (-not $Server) {
  $instances = @(Get-Service -Name 'MSSQLSERVER','MSSQL$*' -ErrorAction SilentlyContinue)
  if ($instances.Count -eq 1) {
    $Server = if ($instances[0].Name -eq 'MSSQLSERVER') { '(local)' } else { "(local)\" + ($instances[0].Name -replace '^MSSQL\$','') }
  } elseif ($instances.Count -gt 1) {
    Say 'More than one SQL Server is installed on this PC. Run again with -Server <name>.' $false; exit 1
  } else {
    Say 'No SQL Server service was found on this PC. Run again with -Server <name>.' $false; exit 1
  }
}
Say "SQL Server: $Server, live database: $DatabaseName, scratch database: $ScratchDatabase"

if (-not $BackupFile) {
  $BackupFile = Get-ChildItem -LiteralPath $BackupDir -Filter '*.bak' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $BackupFile -or -not (Test-Path -LiteralPath $BackupFile)) { Say "No backup file found in $BackupDir. Nothing to test." $false; exit 1 }
Say "Backup file: $BackupFile ($([math]::Round((Get-Item -LiteralPath $BackupFile).Length / 1MB, 1)) MB, written $((Get-Item -LiteralPath $BackupFile).LastWriteTime))"

# Read the file list inside the backup so the restore can put the files somewhere harmless.
$cn = New-Object System.Data.SqlClient.SqlConnection "Server=$Server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=30"
$cn.Open()
try {
  $c = $cn.CreateCommand(); $c.CommandText = "RESTORE FILELISTONLY FROM DISK = N'$BackupFile'"
  $rdr = $c.ExecuteReader(); $files = @()
  while ($rdr.Read()) { $files += [pscustomobject]@{ Logical = $rdr['LogicalName']; Type = $rdr['Type'] } }
  $rdr.Close()
} finally { $cn.Close() }
if ($files.Count -eq 0) { Say 'The backup file has no database files inside it. The file is damaged or is not a GHOST backup.' $false; exit 1 }

$dir = Join-Path $env:TEMP ("ghost-restore-test-" + (Get-Date -Format 'yyyyMMddHHmmss'))
New-Item -ItemType Directory -Force $dir | Out-Null
$moves = ($files | ForEach-Object {
  $ext = if ($_.Type -eq 'L') { 'mdf' } else { 'ldf' }
  "MOVE N'$($_.Logical)' TO N'$(Join-Path $dir ($_.Logical -replace '[^\w]', '_')).$ext'"
}) -join ', '

Say "Restoring into scratch database '$ScratchDatabase' (the live database is not touched)..."
try {
  Sql 'master' "IF DB_ID(N'$ScratchDatabase') IS NOT NULL BEGIN ALTER DATABASE [$ScratchDatabase] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$ScratchDatabase]; END" | Out-Null
  Sql 'master' "RESTORE DATABASE [$ScratchDatabase] FROM DISK = N'$BackupFile' WITH $moves, REPLACE, RECOVERY" | Out-Null
  Say 'Restore finished' $true
} catch {
  Say "Restore failed: $($_.Exception.Message)" $false
  exit 1
}

# Owner, 13 Dec 2026: the rehearsal compares the money tables, not just four names. A restore that loses an expense, a
# supplier payment or a salary row has to fail here, on his machine, before it matters.
$tables = @('Users','Products','Sales','AuditLogs','CashTransactions','ExpenseEntries','SupplierPayments','Shifts','StaffSalaryTerms')
$missing = @()
foreach ($t in $tables) {
  try { if ([int](Sql $ScratchDatabase "SELECT COUNT(*) FROM sys.tables WHERE name='$t'") -eq 0) { $missing += $t } }
  catch { $missing += $t }
}
if ($missing.Count -gt 0) { Say "Tables missing in the restored copy: $($missing -join ', ')" $false }
else { Say 'All main tables are in the restored copy' $true }

# Every count is compared with the live database. "The query ran" is not a result: a restore of an empty file, or of a
# file from another database, has to FAIL here. Before round 13 this check was "$n -ge 0", which is true for zero as well,
# and the table above was asked for as AuditLog when its real name is AuditLogs, so a good restore always printed FAIL.
foreach ($t in $tables) {
  if ($missing -contains $t) { continue }
  $n = $null
  try { $n = [int](Sql $ScratchDatabase "SELECT COUNT(*) FROM [$t]") }
  catch { Say "$t could not be counted in the restored copy: $($_.Exception.Message)" $false; continue }
  $live = $null
  try { $live = [int](Sql $DatabaseName "SELECT COUNT(*) FROM [$t]") } catch { $live = $null }
  $verdict = Test-RowCount -Table $t -Restored $n -Live $live
  Say $verdict.Message $verdict.Ok
}

# An older but non-empty file still restores cleanly, so the newest sale is printed with its date: the owner can see at a
# glance whether this is last night's backup or something from weeks ago.
try {
  $newest = Sql $ScratchDatabase "SELECT CONVERT(varchar(19), MAX([CreatedAt]), 120) FROM [Sales]"
  if ($newest) { Say "Newest sale in the restored copy: $newest" }
  else { Say 'The restored copy has no sales yet (a shop that has not traded).' }
} catch { Say "The newest sale could not be read: $($_.Exception.Message)" $false }

# The live database must be untouched and still online.
try { $liveTables = Sql $DatabaseName 'SELECT COUNT(*) FROM sys.tables'; Say "Live database '$DatabaseName' still reachable ($liveTables tables)" ($liveTables -gt 0) }
catch { Say "Live database '$DatabaseName' could not be reached after the test: $($_.Exception.Message)" $false }

try { Sql 'master' "ALTER DATABASE [$ScratchDatabase] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$ScratchDatabase]" | Out-Null; Say 'Scratch database removed' $true }
catch { Say "Could not remove the scratch database '$ScratchDatabase': $($_.Exception.Message)" $false }
Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue

Say ''
if ($failed) {
  Write-Host 'One or more checks FAILED above. Do not rely on this backup until that is sorted out.' -ForegroundColor Red
  exit 1
}
Say 'If every line says OK, this backup can be restored. Keep the file.'
exit 0

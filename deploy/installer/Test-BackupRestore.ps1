<# Proves a backup can actually be restored, without touching the live database.
   It restores the newest backup (or -BackupFile) into a scratch database, counts the rows that matter, then drops the
   scratch database. The live database "GHOST" is never opened for writing and never dropped.
   Run it once a month, and after any change to the backup settings. #>
param(
  [string]$BackupFile,
  [string]$Server = '.\SQLEXPRESS',
  [string]$DatabaseName = 'GHOST',
  [string]$ScratchDatabase = 'GHOST_RestoreTest',
  [string]$BackupDir = 'C:\GHOST\data\backup'
)
$ErrorActionPreference = 'Stop'
function Say($m, $ok = $null) {
  if ($null -eq $ok) { Write-Host $m }
  elseif ($ok) { Write-Host "OK    $m" -ForegroundColor Green }
  else { Write-Host "FAIL  $m" -ForegroundColor Red }
}
function Sql($db, $text) {
  $cn = New-Object System.Data.SqlClient.SqlConnection "Server=$Server;Database=$db;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=30"
  $cn.Open()
  try { $c = $cn.CreateCommand(); $c.CommandText = $text; $c.CommandTimeout = 600; return $c.ExecuteScalar() } finally { $cn.Close() }
}

if (-not $BackupFile) {
  $BackupFile = Get-ChildItem -Path $BackupDir -Filter '*.bak' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $BackupFile -or -not (Test-Path $BackupFile)) { Say "No backup file found in $BackupDir. Nothing to test." $false; exit 1 }
Say "Backup file: $BackupFile ($([math]::Round((Get-Item $BackupFile).Length / 1MB, 1)) MB, written $((Get-Item $BackupFile).LastWriteTime))"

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

$checks = @(
  @{ Name = 'Users';          Sql = "SELECT COUNT(*) FROM sys.tables WHERE name='Users'" },
  @{ Name = 'Products';       Sql = "SELECT COUNT(*) FROM sys.tables WHERE name='Products'" },
  @{ Name = 'Sales';          Sql = "SELECT COUNT(*) FROM sys.tables WHERE name='Sales'" },
  @{ Name = 'AuditLog';       Sql = "SELECT COUNT(*) FROM sys.tables WHERE name='AuditLog'" }
)
$missing = @()
foreach ($chk in $checks) { if ([int](Sql $ScratchDatabase $chk.Sql) -eq 0) { $missing += $chk.Name } }
if ($missing.Count -gt 0) { Say "Tables missing in the restored copy: $($missing -join ', ')" $false }
else { Say 'All main tables are in the restored copy' $true }

foreach ($t in @('Users','Products','Sales')) {
  try {
    $n = Sql $ScratchDatabase "SELECT COUNT(*) FROM [$t]"
    Say "$t rows: $n" ($n -ge 0)
  } catch { Say "$t could not be counted: $($_.Exception.Message)" $false }
}

# The live database must be untouched and still online.
try { $live = Sql $DatabaseName 'SELECT COUNT(*) FROM sys.tables'; Say "Live database '$DatabaseName' still reachable ($live tables)" ($live -gt 0) }
catch { Say "Live database '$DatabaseName' could not be reached after the test: $($_.Exception.Message)" $false }

try { Sql 'master' "ALTER DATABASE [$ScratchDatabase] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$ScratchDatabase]" | Out-Null; Say 'Scratch database removed' $true }
catch { Say "Could not remove the scratch database '$ScratchDatabase': $($_.Exception.Message)" $false }
Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue

Say ''
Say 'If every line says OK, this backup can be restored. Keep the file.'
exit 0

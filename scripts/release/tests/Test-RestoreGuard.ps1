<# Checks the two safety decisions in deploy\installer\Test-BackupRestore.ps1 that can destroy data or hide a bad backup:
   1. Assert-ScratchDatabaseName - which database names the script is allowed to drop.
   2. Test-RowCount              - whether a row count from the restored copy is believable.
   Both are read out of the installer script and called here, with no SQL Server involved.

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-RestoreGuard.ps1
   Exit code 0 means every case behaved correctly. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$target = [IO.Path]::Combine($here, '..', '..', '..', 'deploy', 'installer', 'Test-BackupRestore.ps1')
if (-not (Test-Path $target)) { Write-Host "FAIL  cannot find $target" -ForegroundColor Red; exit 1 }

# Take the functions out of the script without running the script itself: the rest of it needs a real SQL Server.
$text = Get-Content -Raw -Path $target
foreach ($name in 'Assert-ScratchDatabaseName', 'Test-RowCount') {
  $m = [regex]::Match($text, "(?ms)^function $name\b.*?^}")
  if (-not $m.Success) { Write-Host "FAIL  $name was not found in Test-BackupRestore.ps1" -ForegroundColor Red; exit 1 }
  # Invoke-Expression at this level, so the function lands in the script scope and the cases below can call it.
  Invoke-Expression $m.Value
}
# If the load above ever stops working, every refusal case below would "pass" by accident, because a missing function also
# throws. So the functions are proved to exist before any case runs.
foreach ($name in 'Assert-ScratchDatabaseName', 'Test-RowCount') {
  if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Write-Host "FAIL  $name is not defined after loading it from the script" -ForegroundColor Red; exit 1 }
}

$bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}

# ---- 1. the scratch database name ---------------------------------------------------------------------------------
# Each case names the reason the guard must give, so a refusal for the wrong reason does not pass.
$live = 'GHOST'
$mustRefuse = @(
  @{ Name = 'GHOST';      Because = 'live database' },          # the live database itself
  @{ Name = 'ghost';      Because = 'live database' },          # same name, different case
  @{ Name = 'GHOST2';     Because = 'RestoreTest' },            # a real database on the owner's laptop
  @{ Name = 'GHOST_AUTH02_IT'; Because = 'RestoreTest' },       # another real database on the owner's laptop
  @{ Name = 'master';     Because = 'RestoreTest' },            # a system database
  @{ Name = 'GHOST_Restore'; Because = 'RestoreTest' },         # close to the scratch name, still not it
  @{ Name = '';           Because = 'empty' },                  # nothing given
  @{ Name = 'GHOST_RestoreTest; DROP DATABASE GHOST'; Because = 'only letters, digits and underscore' }  # injection through the name
)
$mustAccept = @('GHOST_RestoreTest', 'ghost_restoretest_2', 'GHOST_RestoreTest_20261204')
foreach ($case in $mustRefuse) {
  try {
    Assert-ScratchDatabaseName -Name $case.Name -LiveName $live
    Report $false "'$($case.Name)' was ACCEPTED and must be refused"
  } catch {
    $msg = $_.Exception.Message
    Report ($msg -like "*$($case.Because)*") "refused '$($case.Name)' because: $msg"
  }
}
foreach ($name in $mustAccept) {
  try { Assert-ScratchDatabaseName -Name $name -LiveName $live; Report $true "accepted '$name'" }
  catch { Report $false "'$name' was REFUSED and must be accepted: $($_.Exception.Message)" }
}
# The live-name rule must also work when the live database's own name looks like a scratch name.
$live = 'GHOST_RestoreTest'
foreach ($name in @('GHOST_RestoreTest', 'ghost_restoretest')) {
  try { Assert-ScratchDatabaseName -Name $name -LiveName $live; Report $false "'$name' was ACCEPTED while it is the live database '$live'" }
  catch { Report ($_.Exception.Message -like '*live database*') "refused '$name' as the live database: $($_.Exception.Message)" }
}
try { Assert-ScratchDatabaseName -Name 'GHOST_RestoreTest_2' -LiveName $live; Report $true "accepted 'GHOST_RestoreTest_2' next to a live database called '$live'" }
catch { Report $false "'GHOST_RestoreTest_2' was refused: $($_.Exception.Message)" }

# ---- 2. the row-count verdict ---------------------------------------------------------------------------------------
$cases = @(
  @{ Table = 'Sales';     Restored = 0;     Live = 0;     Ok = $true;  Why = 'a shop that has not traded yet' },
  @{ Table = 'Sales';     Restored = 0;     Live = 412;   Ok = $false; Why = 'the restore is empty and the live database is not' },
  @{ Table = 'Sales';     Restored = 412;   Live = 412;   Ok = $true;  Why = 'the backup matches the live database' },
  @{ Table = 'Sales';     Restored = 400;   Live = 412;   Ok = $true;  Why = 'a backup from before the last 12 sales' },
  @{ Table = 'Sales';     Restored = 900;   Live = 412;   Ok = $false; Why = 'more rows than the live database: the wrong file' },
  @{ Table = 'Users';     Restored = 0;     Live = 0;     Ok = $true;  Why = 'no users yet' },
  @{ Table = 'Users';     Restored = 0;     Live = 3;     Ok = $false; Why = 'users missing from the restore' },
  @{ Table = 'AuditLogs'; Restored = 5;     Live = $null; Ok = $true;  Why = 'the live database could not be counted, but the restore has rows' },
  @{ Table = 'AuditLogs'; Restored = 0;     Live = $null; Ok = $false; Why = 'nothing to compare and nothing restored' },
  @{ Table = 'AuditLogs'; Restored = $null; Live = 10;    Ok = $false; Why = 'the count itself failed' }
)
foreach ($c in $cases) {
  $v = Test-RowCount -Table $c.Table -Restored $c.Restored -Live $c.Live
  Report ([bool]$v.Ok -eq [bool]$c.Ok) "$($c.Table) restored=$($c.Restored) live=$($c.Live) -> Ok=$($v.Ok), expected $($c.Ok): $($c.Why)"
}

Write-Host ''
if ($bad -gt 0) { Write-Host "$bad case(s) behaved wrongly" -ForegroundColor Red; exit 1 }
Write-Host 'All cases behaved correctly.' -ForegroundColor Green
exit 0

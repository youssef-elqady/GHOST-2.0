<# Checks Merge-ServiceEnvironment from deploy\installer\Install-GHOST.ps1, the function that decides what the GHOST API
   service environment looks like after an install or an upgrade. The bug it guards against is quiet: a re-install run
   without -ExternalBackupDir used to drop Backup__External* and stop the external backup without saying anything.

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerEnvironment.ps1
   Exit code 0 means every case behaved correctly. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$target = [IO.Path]::Combine($here, '..', '..', '..', 'deploy', 'installer', 'Install-GHOST.ps1')
if (-not (Test-Path $target)) { Write-Host "FAIL  cannot find $target" -ForegroundColor Red; exit 1 }

$text = Get-Content -Raw -Path $target
foreach ($name in 'Merge-ServiceEnvironment', 'Get-ExternalBackupDrop') {
  $m = [regex]::Match($text, "(?ms)^function $name\b.*?^}")
  if (-not $m.Success) { Write-Host "FAIL  $name was not found in Install-GHOST.ps1" -ForegroundColor Red; exit 1 }
  Invoke-Expression $m.Value
}
foreach ($name in 'Merge-ServiceEnvironment', 'Get-ExternalBackupDrop') {
  if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Write-Host "FAIL  $name is not defined after loading it" -ForegroundColor Red; exit 1 }
}

$bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}
function EnvValue($entries, [string]$key) {
  $hit = @($entries | Where-Object { $_ -like "$key=*" })
  if ($hit.Count -eq 0) { return $null }
  return $hit[0].Substring($hit[0].IndexOf('=') + 1)
}

# What the installer always recalculates, and the backup defaults it would write on a fresh install.
$recomputed = @{
  'ASPNETCORE_ENVIRONMENT' = 'Production'
  'ConnectionStrings__DefaultConnection' = 'Server=(local);Database=GHOST_LIVE;Integrated Security=True;TrustServerCertificate=True'
  'Authentication__Jwt__SigningKey' = 'NEWKEY'
  'Logging__File__Directory' = 'C:\GHOST\logs'
}
$fresh = [ordered]@{ 'Backup__Enabled' = 'true'; 'Backup__Directory' = 'C:\GHOST\backups'; 'Backup__RetentionCount' = '7'; 'Backup__DailyAt' = '03:00'; 'Backup__BackupOnShiftClose' = 'true' }

# ---- 1. a fresh install: no old environment at all ---------------------------------------------------------------
$r = Merge-ServiceEnvironment -Old @() -Recomputed $recomputed -Fresh $fresh -Explicit @{}
Report ((EnvValue $r.Entries 'Backup__Enabled') -eq 'true') 'fresh install writes the backup defaults'
Report ((EnvValue $r.Entries 'Backup__Directory') -eq 'C:\GHOST\backups') 'fresh install writes the backup folder'
Report ($null -eq (EnvValue $r.Entries 'Backup__ExternalDirectory')) 'fresh install writes no external backup folder'
Report ($r.Carried.Count -eq 0) 'fresh install carries nothing over'

# ---- 2. an upgrade that does not repeat -ExternalBackupDir -------------------------------------------------------
$old = @(
  'ASPNETCORE_ENVIRONMENT=Production',
  'Backup__Enabled=true',
  'Backup__Directory=C:\GHOST\backups',
  'Backup__RetentionCount=30',
  'Backup__ExternalDirectory=E:\GhostBackups',
  'Backup__ExternalDriveMarker=E:\.ghost-backup-drive',
  'Backup__ExternalDriveId=4c1f9a',
  'Authentication__Jwt__SigningKey=OLDKEY',
  'SOMETHING_A_TECHNICIAN_ADDED=1'
)
$r = Merge-ServiceEnvironment -Old $old -Recomputed $recomputed -Fresh $fresh -Explicit @{}
Report ((EnvValue $r.Entries 'Backup__ExternalDirectory') -eq 'E:\GhostBackups') 'upgrade keeps the external backup folder'
Report ((EnvValue $r.Entries 'Backup__ExternalDriveMarker') -eq 'E:\.ghost-backup-drive') 'upgrade keeps the external drive marker'
Report ((EnvValue $r.Entries 'Backup__ExternalDriveId') -eq '4c1f9a') 'upgrade keeps the external drive id'
Report ((EnvValue $r.Entries 'Backup__RetentionCount') -eq '30') 'upgrade keeps a hand-edited retention count'
Report ((EnvValue $r.Entries 'SOMETHING_A_TECHNICIAN_ADDED') -eq '1') 'upgrade keeps an entry a technician added by hand'
Report ((EnvValue $r.Entries 'Authentication__Jwt__SigningKey') -eq 'NEWKEY') 'upgrade still replaces the signing key'
Report ($r.Carried -contains 'Backup__ExternalDirectory') 'the carried-over list names the external backup folder'

# ---- 3. an upgrade that moves the external folder ------------------------------------------------------------------
$explicit = @{ 'Backup__ExternalDirectory' = 'F:\Backups'; 'Backup__ExternalDriveMarker' = 'F:\.ghost-backup-drive' }
$r = Merge-ServiceEnvironment -Old $old -Recomputed $recomputed -Fresh $fresh -Explicit $explicit
Report ((EnvValue $r.Entries 'Backup__ExternalDirectory') -eq 'F:\Backups') 'a new -ExternalBackupDir wins over the old one'
Report ((EnvValue $r.Entries 'Backup__ExternalDriveMarker') -eq 'F:\.ghost-backup-drive') 'the marker follows the new folder'
$dropList = @(Get-ExternalBackupDrop -ExternalBackupDir 'F:\Backups' -ExternalDriveId '')
Report ($dropList -contains 'Backup__ExternalDriveId') 'a new folder with no drive id asks for the old id to be dropped'
$r = Merge-ServiceEnvironment -Old $old -Recomputed $recomputed -Fresh $fresh -Explicit @{ 'Backup__ExternalDirectory' = 'F:\Backups' } -Drop $dropList
Report ($null -eq (EnvValue $r.Entries 'Backup__ExternalDriveId')) 'the old drive id is gone from the merged environment'
Report ($r.Carried -notcontains 'Backup__ExternalDriveId') 'and it is not reported as kept'
Report ((@(Get-ExternalBackupDrop -ExternalBackupDir 'F:\Backups' -ExternalDriveId 'newid')).Count -eq 0) 'a new folder with a new id drops nothing'
Report ((@(Get-ExternalBackupDrop -ExternalBackupDir '' -ExternalDriveId '')).Count -eq 0) 'no parameters drops nothing'
Report ((@(Get-ExternalBackupDrop -ExternalBackupDir '' -ExternalDriveId 'id1')).Count -eq 0) 'a drive id on its own drops nothing'

# ---- 3b. moving the folder and naming the new drive in the same run ------------------------------------------------
$explicit = @{ 'Backup__ExternalDirectory' = 'F:\Backups'; 'Backup__ExternalDriveMarker' = 'F:\.ghost-backup-drive'; 'Backup__ExternalDriveId' = 'newid' }
$r = Merge-ServiceEnvironment -Old $old -Recomputed $recomputed -Fresh $fresh -Explicit $explicit -Drop @()
Report ((EnvValue $r.Entries 'Backup__ExternalDriveId') -eq 'newid') 'a new id given with the new folder is used'

# ---- 3c. the drop list on its own ----------------------------------------------------------------------------------
$r = Merge-ServiceEnvironment -Old $old -Recomputed $recomputed -Fresh $fresh -Explicit @{} -Drop @('Backup__ExternalDriveId')
Report ($null -eq (EnvValue $r.Entries 'Backup__ExternalDriveId')) 'a dropped key does not survive the merge'
Report ((EnvValue $r.Entries 'Backup__ExternalDirectory') -eq 'E:\GhostBackups') 'dropping one key leaves the others alone'

# ---- 4. an upgrade that only sets the drive id ---------------------------------------------------------------------
$r = Merge-ServiceEnvironment -Old $old -Recomputed $recomputed -Fresh $fresh -Explicit @{ 'Backup__ExternalDriveId' = '9z9z9z' }
Report ((EnvValue $r.Entries 'Backup__ExternalDriveId') -eq '9z9z9z') 'a new -ExternalDriveId wins over the old one'
Report ((EnvValue $r.Entries 'Backup__ExternalDirectory') -eq 'E:\GhostBackups') 'the external folder is still kept'

# ---- 5. junk in the old environment must not break the install -----------------------------------------------------
$r = Merge-ServiceEnvironment -Old @('', 'novaluehere', 'Backup__Enabled=true') -Recomputed $recomputed -Fresh $fresh -Explicit @{}
Report ((EnvValue $r.Entries 'Backup__Enabled') -eq 'true') 'a malformed old entry is ignored and the install still writes the defaults'
Report (@($r.Entries | Where-Object { $_ -notlike '*=*' }).Count -eq 0) 'no malformed entry reaches the service environment'

Write-Host ''
if ($bad -gt 0) { Write-Host "$bad case(s) behaved wrongly" -ForegroundColor Red; exit 1 }
Write-Host 'All cases behaved correctly.' -ForegroundColor Green
exit 0

<# Removes the GHOST services, startup task and shortcuts. NEVER deletes the database. Backups are deleted only with
   -RemoveBackups AND the typed phrase. Program files are removed only with -RemoveProgramFiles. #>
param([string]$InstallDir = 'C:\GHOST', [switch]$RemoveProgramFiles, [switch]$RemoveBackups, [string]$BackupDir = 'C:\GHOST\backups')
$ErrorActionPreference = 'Continue'
# Deletes a folder tree, including names that contain square brackets. Remove-Item -Recurse is not used here because
# Windows PowerShell 5.1 re-reads every child path as a wildcard while it deletes, and the screen build has folders like
# .next\server\app\admin\debts\[recordId]. The .NET call takes the path literally and cannot half-fail on a bracket.
function Remove-GhostTree([string]$Path) {
  if (-not (Test-Path -LiteralPath $Path)) { return }
  try {
    if ([IO.Directory]::Exists($Path)) { [IO.Directory]::Delete($Path, $true) }
    elseif ([IO.File]::Exists($Path)) { [IO.File]::Delete($Path) }
  } catch { Write-Warning "Could not delete $Path : $($_.Exception.Message)" }
}
# The install folder is read from the service that is actually running, not assumed to be C:\GHOST: the owner's machine
# installs on E:, and this report called the desktop app missing and pointed at a log folder that does not exist
# (5 Dec 2026). Split by hand so the same answer comes out on PowerShell 5.1 and 7, and on any drive.
function Get-GhostInstallDirFromServicePath([string]$ServicePath, [string]$Default = 'C:\GHOST') {
  if ([string]::IsNullOrWhiteSpace($ServicePath)) { return $Default }
  $p = $ServicePath.Trim()
  if ($p.StartsWith('"')) {
    $end = $p.IndexOf('"', 1)
    if ($end -gt 1) { $p = $p.Substring(1, $end - 1) }
  } else {
    $p = ($p -split '\s+')[0]
  }
  $parts = @($p -split '[\\/]')
  $n = $parts.Count
  if ($n -lt 4) { return $Default }
  if ($parts[$n - 2] -ne 'api' -or $parts[$n - 3] -ne 'app') { return $Default }
  return ($parts[0..($n - 4)] -join '\')
}

function Get-GhostInstallDir([string]$Default = 'C:\GHOST') {
  $svc = Get-CimInstance Win32_Service -Filter "Name='GHOST API'" -ErrorAction SilentlyContinue
  $path = ''
  if ($svc) { $path = [string]$svc.PathName }
  return (Get-GhostInstallDirFromServicePath $path $Default)
}
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Write-Host 'Run as administrator.'; exit 1 }
# An install on E: must be removed from E:. The service knows where it lives, so the default is read from it unless the
# caller passed -InstallDir or -BackupDir themselves.
if (-not $PSBoundParameters.ContainsKey('InstallDir')) { $InstallDir = Get-GhostInstallDir }
if (-not $PSBoundParameters.ContainsKey('BackupDir')) { $BackupDir = Join-Path $InstallDir 'backups' }
Stop-ScheduledTask -TaskName 'GHOST Frontend' -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'GHOST Frontend' -Confirm:$false -ErrorAction SilentlyContinue
Stop-ScheduledTask -TaskName 'GHOST API Watchdog' -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName 'GHOST API Watchdog' -Confirm:$false -ErrorAction SilentlyContinue
if (Get-Service 'GHOST API' -ErrorAction SilentlyContinue) { Stop-Service 'GHOST API' -Force; & sc.exe delete 'GHOST API' | Out-Null }
Get-Process -Name node -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\app\*" } | Stop-Process -Force
Get-Process -Name GHOST -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir\app\*" } | Stop-Process -Force
$desktopDir = [Environment]::GetFolderPath('CommonDesktopDirectory')
foreach ($n in 'GHOST Staff.lnk','GHOST Admin.lnk','GHOST.lnk') { Remove-Item -LiteralPath (Join-Path $desktopDir $n) -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('CommonStartup')) 'GHOST.lnk') -ErrorAction SilentlyContinue
Remove-GhostTree (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'GHOST')
Write-Host 'Services, task and shortcuts removed.'
if ($RemoveProgramFiles) { Remove-GhostTree (Join-Path $InstallDir 'app'); Write-Host 'Program files removed. Logs are kept.' }
if ($RemoveBackups) {
  $a = Read-Host "Type DELETE BACKUPS to permanently delete everything in $BackupDir"
  if ($a -ceq 'DELETE BACKUPS') { Remove-GhostTree $BackupDir; Write-Host 'Backups deleted.' } else { Write-Host 'Backups kept.' }
}
Write-Host 'The GHOST database was NOT touched. It stays in SQL Server. Backups were kept unless you confirmed above.'

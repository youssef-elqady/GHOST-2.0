<# Removes the GHOST services, startup task and shortcuts. NEVER deletes the database. Backups are deleted only with
   -RemoveBackups AND the typed phrase. Program files are removed only with -RemoveProgramFiles. #>
param([string]$InstallDir = 'C:\GHOST', [switch]$RemoveProgramFiles, [switch]$RemoveBackups, [string]$BackupDir = 'C:\GHOST\backups')
$ErrorActionPreference = 'Continue'
# Deletes a folder tree, including names that contain square brackets. Remove-Item -Recurse is not used here because
# Windows PowerShell 5.1 re-reads every child path as a wildcard while it deletes, and the screen build has folders like
# .next\server\app\admin\debts\[recordId]. The .NET call takes the path literally and cannot half-fail on a bracket.
function Remove-GhostTree([string]$Path) {
  # Returns $true when the path is gone, $false when it could not be removed. Callers must look at the answer: a folder
  # that survives the delete makes Copy-Item copy the new tree INSIDE the old one, and the services then start old files.
  # Read-only files (the desktop build ships some, and Windows keeps the attribute on copy) make [IO.Directory]::Delete
  # throw, so the attributes are cleared first, with -LiteralPath so a bracketed name cannot hide a file from the sweep.
  if (-not (Test-Path -LiteralPath $Path)) { return $true }
  try {
    if ([IO.Directory]::Exists($Path)) {
      Get-ChildItem -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
        try { $_.Attributes = [IO.FileAttributes]::Normal } catch { }
      }
      [IO.Directory]::Delete($Path, $true)
    } elseif ([IO.File]::Exists($Path)) {
      [IO.File]::SetAttributes($Path, [IO.FileAttributes]::Normal)
      [IO.File]::Delete($Path)
    }
    if (Test-Path -LiteralPath $Path) { Write-Warning "Could not delete $Path : it is still there."; return $false }
    return $true
  } catch {
    Write-Warning "Could not delete $Path : $($_.Exception.Message)"
    return $false
  }
}
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Write-Host 'Run as administrator.'; exit 1 }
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
if (-not (Remove-GhostTree (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'GHOST'))) {
  Write-Host 'The Start Menu folder could not be removed. It is empty of GHOST shortcuts once the program files are gone.' -ForegroundColor Yellow
}
Write-Host 'Services, task and shortcuts removed.'
if ($RemoveProgramFiles) {
  if (Remove-GhostTree (Join-Path $InstallDir 'app')) { Write-Host 'Program files removed. Logs are kept.' }
  else { Write-Host "The program files were NOT removed: something is still using $(Join-Path $InstallDir 'app') or a file in it is locked. Close GHOST and run this again. Logs are kept." -ForegroundColor Red }
}
if ($RemoveBackups) {
  $a = Read-Host "Type DELETE BACKUPS to permanently delete everything in $BackupDir"
  if ($a -ceq 'DELETE BACKUPS') {
    if (Remove-GhostTree $BackupDir) { Write-Host 'Backups deleted.' }
    else { Write-Host "The backups were NOT deleted: they are still in $BackupDir. A backup file is locked or read-only. Close anything using them and run this again." -ForegroundColor Red }
  } else { Write-Host 'Backups kept.' }
}
Write-Host 'The GHOST database was NOT touched. It stays in SQL Server. Backups were kept unless you confirmed above.'

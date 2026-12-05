<# Checks that the technician's report and the uninstaller find the install folder on the drive it was installed to.
   Both used to assume C:\GHOST, so on the owner's E: machine Check-GHOST.ps1 reported the desktop app as missing and
   pointed at a log folder that does not exist, and Uninstall-GHOST.ps1 -RemoveProgramFiles would have quietly left the
   program files where they were (5 Dec 2026).

   The function is read out of the two real scripts, so a script that loses it fails here.

   Run on Windows (PowerShell 5.1 or 7) or anywhere with PowerShell installed:
     powershell -NoProfile -ExecutionPolicy Bypass -File deploy\installer\tests\Test-InstallDir.ps1
   Exit code 0 means every case behaved correctly. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')

$bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}

foreach ($file in 'Check-GHOST.ps1', 'Uninstall-GHOST.ps1') {
  $path = [IO.Path]::Combine($root, 'deploy', 'installer', $file)
  if (-not (Test-Path $path)) { Write-Host "FAIL  cannot find $path" -ForegroundColor Red; exit 1 }
  $text = Get-Content -Raw -Path $path
  $m = [regex]::Match($text, '(?ms)^function Get-GhostInstallDirFromServicePath\b.*?^}')
  Report $m.Success "$file carries Get-GhostInstallDirFromServicePath"
  if ($m.Success) { Invoke-Expression $m.Value }
  if ($file -eq 'Uninstall-GHOST.ps1') {
    Report ($text -match "PSBoundParameters\.ContainsKey\('InstallDir'\)") 'the uninstaller only overrides -InstallDir when it was not passed'
  }
}

if (-not (Get-Command Get-GhostInstallDirFromServicePath -ErrorAction SilentlyContinue)) {
  Write-Host 'FAIL  the function is not defined after loading it' -ForegroundColor Red
  exit 1
}

$cases = @(
  @{ name = 'a default C: install'; path = 'C:\GHOST\app\api\GHOST.API.exe'; want = 'C:\GHOST' },
  @{ name = 'an install on E:'; path = 'E:\GHOST\app\api\GHOST.API.exe'; want = 'E:\GHOST' },
  @{ name = 'a quoted path with spaces'; path = '"D:\Shop Files\GHOST\app\api\GHOST.API.exe"'; want = 'D:\Shop Files\GHOST' },
  @{ name = 'an unquoted path with arguments'; path = 'E:\GHOST\app\api\GHOST.API.exe --serve'; want = 'E:\GHOST' },
  @{ name = 'a folder named app on another drive'; path = 'F:\Venues\Cairo\app\api\GHOST.API.exe'; want = 'F:\Venues\Cairo' },
  @{ name = 'a service that is not a GHOST install'; path = 'C:\Tools\api\GHOST.API.exe'; want = 'C:\GHOST' },
  @{ name = 'no service at all'; path = ''; want = 'C:\GHOST' }
)

foreach ($c in $cases) {
  $got = Get-GhostInstallDirFromServicePath $c.path
  Report ($got -eq $c.want) ("{0}: '{1}' -> '{2}' (wanted '{3}')" -f $c.name, $c.path, $got, $c.want)
}

# An explicit default still wins when there is no service to ask.
$got = Get-GhostInstallDirFromServicePath '' 'G:\Custom'
Report ($got -eq 'G:\Custom') "an explicit default is used when the service is missing ('$got')"

if ($bad -eq 0) { Write-Host ''; Write-Host 'All install-folder checks passed.' -ForegroundColor Green }
else { Write-Host ''; Write-Host "$bad check(s) failed." -ForegroundColor Red }
exit $bad

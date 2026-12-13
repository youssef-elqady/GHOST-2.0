<# Proves the message the installer prints when the restore rehearsal will not be able to run.

   Why this file exists: the rehearsal creates and drops a scratch database, which needs CREATE DATABASE. On an instance
   GHOST installed itself the service account is sysadmin there, so it works. On an instance GHOST did not install - the
   developer's laptop, where GHOST sits on a default instance - the service account is only db_owner, so the rehearsal
   reports a permission error and nothing else does. The installer has to say that at install time, with the statement
   that fixes it, instead of leaving the owner to meet it in the backup screen weeks later.

   What is proven here:
     - our own instance prints nothing, because there is nothing to warn about
     - sysadmin, or an explicit CREATE ANY DATABASE grant, prints nothing
     - db_owner only prints a message that names the instance, the rehearsal, what is NOT affected, and the exact
       statement to run
     - the message does not promise that GHOST will fix it

   Run: pwsh -NoProfile -File scripts/release/tests/Test-InstallerRehearsalMessage.ps1
   Exit code 0 means the message is true and actionable. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$script:failed = 0
function Fail($m) { $script:failed++; Write-Host ("FAIL  " + $m) -ForegroundColor Red }
function Ok($m) { Write-Host ("PASS  " + $m) -ForegroundColor Green }

$src = Get-Content -LiteralPath $installerPath -Raw
$m = [regex]::Match($src, '(?ms)^function\s+Get-RehearsalPermissionMessage\b.*?^\}')
if (-not $m.Success) { Fail 'the installer no longer defines Get-RehearsalPermissionMessage'; exit 1 }
Invoke-Expression $m.Value
if (-not (Get-Command Get-RehearsalPermissionMessage -ErrorAction SilentlyContinue)) { Fail 'the function did not load'; exit 1 }
Ok 'Get-RehearsalPermissionMessage loads out of the installer'

if ((Get-RehearsalPermissionMessage -OursInstance $true -IsSysadmin $false -HasCreateAnyDatabase $false -Instance 'GHOSTSQL')) { Fail 'our own instance printed a warning' } else { Ok 'our own instance prints nothing' }
if ((Get-RehearsalPermissionMessage -OursInstance $false -IsSysadmin $true -HasCreateAnyDatabase $false -Instance 'MSSQLSERVER')) { Fail 'a sysadmin account printed a warning' } else { Ok 'sysadmin prints nothing' }
if ((Get-RehearsalPermissionMessage -OursInstance $false -IsSysadmin $false -HasCreateAnyDatabase $true -Instance 'MSSQLSERVER')) { Fail 'an explicit grant printed a warning' } else { Ok 'an explicit CREATE ANY DATABASE grant prints nothing' }

$msg = Get-RehearsalPermissionMessage -OursInstance $false -IsSysadmin $false -HasCreateAnyDatabase $false -Instance 'MSSQLSERVER'
if (-not $msg) { Fail 'db_owner only printed nothing'; exit 1 }
foreach ($needle in 'restore rehearsal', 'MSSQLSERVER', 'CREATE DATABASE', 'GRANT CREATE ANY DATABASE', 'NT AUTHORITY\SYSTEM', 'not affected', 'does not grant it by itself') {
  if ($msg -notlike "*$needle*") { Fail "the message does not contain '$needle'" } else { Ok "the message contains '$needle'" }
}
if ($msg -like '*GHOST will fix*' -or $msg -like '*will be granted*') { Fail 'the message promises a fix GHOST does not perform' } else { Ok 'the message promises nothing GHOST does not do' }

Write-Host ''
if ($script:failed -gt 0) { Write-Host ("$($script:failed) check(s) failed.") -ForegroundColor Red; exit 1 }
Write-Host 'Rehearsal permission message: all checks passed.' -ForegroundColor Green
exit 0

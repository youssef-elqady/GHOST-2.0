<# Checks the decisions in deploy\installer\Install-GHOST.ps1 that decide whether an upgrade may go ahead at all and how it
   reports itself when it does not finish. No Windows and no SQL Server needed.

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerUpgrade.ps1
   Exit code 0 means every case behaved correctly. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$target = [IO.Path]::Combine($here, '..', '..', '..', 'deploy', 'installer', 'Install-GHOST.ps1')
if (-not (Test-Path $target)) { Write-Host "FAIL  cannot find $target" -ForegroundColor Red; exit 1 }

$text = Get-Content -Raw -Path $target
foreach ($name in 'Get-OpenShiftDecision', 'Get-InstallOutcome') {
  $m = [regex]::Match($text, "(?ms)^function $name\b.*?^}")
  if (-not $m.Success) { Write-Host "FAIL  $name was not found in Install-GHOST.ps1" -ForegroundColor Red; exit 1 }
  Invoke-Expression $m.Value
}
foreach ($name in 'Get-OpenShiftDecision', 'Get-InstallOutcome') {
  if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Write-Host "FAIL  $name is not defined after loading it" -ForegroundColor Red; exit 1 }
}

$bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}

# ---- an open shift stops the upgrade unless the phrase is typed exactly ---------------------------------------------
$d = Get-OpenShiftDecision -OpenShifts 0 -Answer ''
Report ($d.Proceed -and -not $d.Message) 'no open shift: the upgrade goes ahead without asking'

$d = Get-OpenShiftDecision -OpenShifts 1 -Answer ''
Report (-not $d.Proceed) 'one open shift and an empty answer: the upgrade is refused'
Report ($d.Message -like '*shift is still open*') "the refusal says why: $($d.Message)"

$d = Get-OpenShiftDecision -OpenShifts 1 -Answer 'yes'
Report (-not $d.Proceed) 'one open shift and "yes": still refused, because only the phrase counts'

$d = Get-OpenShiftDecision -OpenShifts 1 -Answer 'upgrade with open shift'
Report (-not $d.Proceed) 'the phrase in lower case is refused, so a stray Enter-like answer cannot slip through'

$d = Get-OpenShiftDecision -OpenShifts 1 -Answer 'UPGRADE WITH OPEN SHIFT'
Report ($d.Proceed) 'the exact phrase lets the upgrade go ahead'
Report ($d.Message -like '*as confirmed*') "and it says so: $($d.Message)"

$d = Get-OpenShiftDecision -OpenShifts 3 -Answer 'UPGRADE WITH OPEN SHIFT'
Report ($d.Proceed) 'several open shifts behave like one'

# ---- a shift check that could not run is not the same answer as "no shift is open" --------------------------------
$d = Get-OpenShiftDecision -OpenShifts 0 -Answer '' -CheckFailed
Report (-not $d.Proceed) 'the shift table could not be read and nothing was typed: the upgrade is refused'
Report ($d.Message -like '*could not read the shift table*') "the refusal says why: $($d.Message)"
Report ($d.Message -like '*Nothing was changed*') 'and it says nothing was changed'

$d = Get-OpenShiftDecision -OpenShifts 0 -Answer 'yes' -CheckFailed
Report (-not $d.Proceed) 'a typed "yes" does not count when the check could not run'

$d = Get-OpenShiftDecision -OpenShifts 0 -Answer 'UPGRADE WITH OPEN SHIFT' -CheckFailed
Report ($d.Proceed) 'the same typed phrase lets it go ahead when the check could not run'
Report ($d.Message -like '*could not run*') "and it says the check did not run: $($d.Message)"

# The wiring matters as much as the decision: the installer must carry the failure through instead of turning it into 0.
Report ($text -notmatch 'catch\s*\{\s*\$openShifts\s*=\s*0\s*\}') 'Install-GHOST.ps1 no longer sets the open-shift count to 0 when the query throws'
Report ($text -match '\$openShifts\s*-gt\s*0\s*-or\s*\$shiftCheckFailed') 'it asks for the phrase when the check could not run'
Report ($text -match '-CheckFailed:\$shiftCheckFailed') 'and it passes the failed check to the decision'

# ---- the closing line has to match what happened ---------------------------------------------------------------
$o = Get-InstallOutcome -Ready $true -LastReady $null -IsUpgrade $true
Report ($o.Finished) 'a ready API reports the install as finished'

$o = Get-InstallOutcome -Ready $false -LastReady ([pscustomobject]@{ migrationsApplied = $false; databaseReachable = $true }) -IsUpgrade $true
Report (-not $o.Finished) 'a schema that is behind is not reported as finished'
Report ($o.Reason -like '*schema is behind*') "and it says why: $($o.Reason)"

$o = Get-InstallOutcome -Ready $false -LastReady ([pscustomobject]@{ migrationsApplied = $true; databaseReachable = $false }) -IsUpgrade $false
Report (-not $o.Finished) 'a database the API cannot open is not reported as finished'
Report ($o.Reason -like '*cannot open the database*') "and it says why: $($o.Reason)"

$o = Get-InstallOutcome -Ready $false -LastReady $null -IsUpgrade $true
Report (-not $o.Finished) 'an API that never answered is not reported as finished'
Report ($o.Reason -like '*did not become ready*') "and it says why: $($o.Reason)"

$o = Get-InstallOutcome -Ready $false -LastReady ([pscustomobject]@{ migrationsApplied = $true; databaseReachable = $true }) -IsUpgrade $false
Report ((-not $o.Finished) -and $o.Reason -like '*did not become ready*') 'a ready-looking but unconfirmed API still does not finish the install'

Write-Host ''
if ($bad -gt 0) { Write-Host "$bad case(s) behaved wrongly" -ForegroundColor Red; exit 1 }
Write-Host 'All cases behaved correctly.' -ForegroundColor Green
exit 0

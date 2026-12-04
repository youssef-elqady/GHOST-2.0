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
foreach ($name in 'Get-OpenShiftDecision') {
  $m = [regex]::Match($text, "(?ms)^function $name\b.*?^}")
  if (-not $m.Success) { Write-Host "FAIL  $name was not found in Install-GHOST.ps1" -ForegroundColor Red; exit 1 }
  Invoke-Expression $m.Value
}
foreach ($name in 'Get-OpenShiftDecision') {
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

Write-Host ''
if ($bad -gt 0) { Write-Host "$bad case(s) behaved wrongly" -ForegroundColor Red; exit 1 }
Write-Host 'All cases behaved correctly.' -ForegroundColor Green
exit 0

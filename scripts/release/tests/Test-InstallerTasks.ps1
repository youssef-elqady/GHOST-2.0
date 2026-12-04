<# Checks the two task-registration decisions in deploy\installer\Install-GHOST.ps1 that can stop an install on a real PC:
   1. New-GhostWatchdogTrigger - the watchdog repetition, which must not carry [TimeSpan]::MaxValue.
   2. Register-GhostTaskSafe    - retry, and report instead of aborting the install.
   The Windows cmdlets are replaced with stubs here, so this runs anywhere, with no Task Scheduler.

   Run on Windows (PowerShell 5.1 or 7) or anywhere with PowerShell installed:
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerTasks.ps1
   Exit code 0 means every case behaved correctly. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$target = [IO.Path]::Combine($here, '..', '..', '..', 'deploy', 'installer', 'Install-GHOST.ps1')
if (-not (Test-Path $target)) { Write-Host "FAIL  cannot find $target" -ForegroundColor Red; exit 1 }

$text = Get-Content -Raw -Path $target
foreach ($name in 'New-GhostWatchdogTrigger', 'Register-GhostTaskSafe') {
  $m = [regex]::Match($text, "(?ms)^function $name\b.*?^}")
  if (-not $m.Success) { Write-Host "FAIL  $name was not found in Install-GHOST.ps1" -ForegroundColor Red; exit 1 }
  Invoke-Expression $m.Value
}
foreach ($name in 'New-GhostWatchdogTrigger', 'Register-GhostTaskSafe') {
  if (-not (Get-Command $name -ErrorAction SilentlyContinue)) { Write-Host "FAIL  $name is not defined after loading it" -ForegroundColor Red; exit 1 }
}

$bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}

# Stubs for the Windows cmdlets, and a Start-Sleep that does not actually wait.
$script:stubCalls = @()
$script:stubInsistsOnDuration = $false
function Start-Sleep { param($Seconds, $Milliseconds) }
function New-ScheduledTaskTrigger {
  param([switch]$Once, [datetime]$At, $RepetitionInterval, $RepetitionDuration)
  $given = $PSBoundParameters.ContainsKey('RepetitionDuration')
  $script:stubCalls += [pscustomobject]@{ DurationGiven = $given; Duration = $RepetitionDuration }
  if ($script:stubInsistsOnDuration -and -not $given) { throw 'The RepetitionInterval and RepetitionDuration Job trigger parameters must be specified together.' }
  return [pscustomobject]@{ Repetition = [pscustomobject]@{ Interval = $RepetitionInterval; Duration = $RepetitionDuration } }
}

# ---- 1. the watchdog trigger ---------------------------------------------------------------------------------------
$script:stubCalls = @()
$script:stubInsistsOnDuration = $false
$t = New-GhostWatchdogTrigger -StartAt (Get-Date) -EveryMinutes 2
Report ($script:stubCalls.Count -eq 1) 'the watchdog trigger is created on the first try on a normal build'
Report (-not $script:stubCalls[0].DurationGiven) 'it is created WITHOUT RepetitionDuration, which means repeat with no end'
Report ($null -eq $t.Repetition.Duration) 'no duration is left on the trigger'

# A build that insists on a duration gets one, and it is finite: [TimeSpan]::MaxValue serialises to
# P99999999DT23H59M59S, which the task scheduler refuses with "incorrectly formatted or out of range".
$script:stubCalls = @()
$script:stubInsistsOnDuration = $true
$t = New-GhostWatchdogTrigger -StartAt (Get-Date) -EveryMinutes 2
Report ($script:stubCalls.Count -eq 2) 'a build that insists on a duration is retried with one'
$d = $t.Repetition.Duration
Report ($d -is [TimeSpan]) 'the fallback duration is a TimeSpan'
Report ($d.TotalDays -gt 0 -and $d.TotalDays -le 3650) "the fallback duration is finite: $($d.TotalDays) days"
Report ($d -ne [TimeSpan]::MaxValue) 'the fallback is never [TimeSpan]::MaxValue'
$script:stubInsistsOnDuration = $false

# ---- 2. registering a task fails soft ------------------------------------------------------------------------------
$r = Register-GhostTaskSafe -TaskName 'GHOST Frontend' -Register { }
Report ($r.Ok -and $r.Attempts -eq 1) 'a task that registers first time is reported ok on attempt 1'

$script:tries = 0
$r = Register-GhostTaskSafe -TaskName 'GHOST Frontend' -Register { $script:tries++; if ($script:tries -lt 2) { throw 'transient' } }
Report ($r.Ok -and $r.Attempts -eq 2) 'a task that fails once is retried and reported ok on attempt 2'

$r = Register-GhostTaskSafe -TaskName 'GHOST Frontend' -Register { throw 'the scheduler said no' }
Report ((-not $r.Ok) -and $r.Attempts -eq 2) 'a task that always fails is reported as not ok after two attempts'
Report ($r.Error -like '*the scheduler said no*') "the failure keeps the reason: $($r.Error)"

# ---- 3. the script itself must not go back to the value that breaks -------------------------------------------------
Report (-not ($text -match 'RepetitionDuration\s*=\s*\(\[TimeSpan\]::MaxValue\)')) 'Install-GHOST.ps1 no longer assigns [TimeSpan]::MaxValue to a repetition duration'

Write-Host ''
if ($bad -gt 0) { Write-Host "$bad case(s) behaved wrongly" -ForegroundColor Red; exit 1 }
Write-Host 'All cases behaved correctly.' -ForegroundColor Green
exit 0

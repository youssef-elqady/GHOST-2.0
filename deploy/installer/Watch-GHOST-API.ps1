<# Keeps the GHOST API answering. Started every 2 minutes by the task "GHOST API Watchdog".
   It only starts or restarts the service; it never touches the database and never applies a migration.
   Restarts are capped per hour so a real fault is reported instead of being hidden by a loop. #>
param(
  [string]$ServiceName = 'GHOST API',
  [string]$LogDir = 'C:\GHOST\logs',
  [string]$ApiUrl = 'http://localhost:5153',
  [int]$MaxRestartsPerHour = 5
)
$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force $LogDir | Out-Null
$log = Join-Path $LogDir ("watchdog-{0}.log" -f (Get-Date -Format 'yyyyMMdd'))
function Log($m) { Add-Content -Path $log -Value ("{0} {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m) }

function Test-Ready {
  try { $r = Invoke-RestMethod -Uri "$ApiUrl/health/ready" -TimeoutSec 5; return ($r.status -eq 'Ready') } catch { return $false }
}

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $svc) { Log "Service '$ServiceName' is not installed. Nothing to watch."; exit 0 }

if ($svc.Status -ne 'Running') {
  Log "Service was $($svc.Status). Starting it."
  try { Start-Service $ServiceName; Start-Sleep -Seconds 5 } catch { Log "Start failed: $($_.Exception.Message)" }
}

if (Test-Ready) { exit 0 }

# Not ready: give it a moment, then restart - but only up to the cap.
for ($i = 0; $i -lt 6; $i++) { Start-Sleep -Seconds 5; if (Test-Ready) { Log 'Became ready on its own.'; exit 0 } }

$stateFile = Join-Path $LogDir 'watchdog-restarts.json'
$state = @()
try { $state = @(Get-Content $stateFile -Raw | ConvertFrom-Json) } catch { $state = @() }
$cutoff = (Get-Date).AddHours(-1)
$recent = @($state | Where-Object { [datetime]$_ -gt $cutoff })
if ($recent.Count -ge $MaxRestartsPerHour) {
  Log "Not ready and already restarted $($recent.Count) times in the last hour. Not restarting again: this needs a person. Run Check-GHOST.ps1 and read the API log."
  exit 0
}

Log "Not ready after 30 seconds. Restarting the service (restart $($recent.Count + 1) in the last hour)."
try { Restart-Service $ServiceName -Force; Start-Sleep -Seconds 8 } catch { Log "Restart failed: $($_.Exception.Message)" }
$recent += (Get-Date).ToString('o')
try { ($recent | ConvertTo-Json -Compress) | Set-Content -Path $stateFile -Encoding UTF8 } catch { }
if (Test-Ready) { Log 'Ready after restart.' } else { Log 'Still not ready after restart.' }
exit 0

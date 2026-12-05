<# Health report for the technician. Read only. #>
$ok = $true
# Reads /health/ready whatever its status. The endpoint answers 503 when the schema is behind, and Invoke-RestMethod
# throws on that - which is why the "schema needs updating" answer never printed (reviewer #2, 4 Dec 2026).
function Get-ReadyState([string]$Url) {
    try {
        $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5
        return ($r.Content | ConvertFrom-Json)
    } catch {
        $resp = $_.Exception.Response
        if ($resp) {
            try {
                $text = $null
                # Windows PowerShell 5.1 gives a WebException whose response has a stream; PowerShell 7 gives a response with
                # Content. Both are handled, so the script behaves the same on the PC and on a technician's newer shell.
                if ($resp.PSObject.Methods['GetResponseStream']) {
                    $stream = $resp.GetResponseStream()
                    if ($stream) {
                        $reader = New-Object System.IO.StreamReader($stream)
                        $text = $reader.ReadToEnd(); $reader.Close()
                    }
                } elseif ($resp.Content) {
                    $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                }
                if ($text) { return ($text | ConvertFrom-Json) }
            } catch { }
        }
        throw
    }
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
function Line($name, $good, $detail) { $c = if ($good) { 'Green' } else { 'Red' }; Write-Host ("{0,-28} {1}  {2}" -f $name, $(if ($good) { 'OK' } else { 'PROBLEM' }), $detail) -ForegroundColor $c; if (-not $good) { $script:ok = $false } }
$api = Get-Service 'GHOST API' -ErrorAction SilentlyContinue
Line 'GHOST API service' ($api -and $api.Status -eq 'Running') ($api.Status)
$t = Get-ScheduledTask -TaskName 'GHOST Frontend' -ErrorAction SilentlyContinue
Line 'Screen startup task' ($null -ne $t) ($t.State)
try { $l = Invoke-RestMethod 'http://localhost:5153/health/live' -TimeoutSec 5; Line 'API alive' $true '' } catch { Line 'API alive' $false $_.Exception.Message }
try {
    $r = Get-ReadyState 'http://localhost:5153/health/ready'
    Line 'Database and schema ready' ($r.status -eq 'Ready') ($r | ConvertTo-Json -Compress)
    # A schema that needs an upgrade is its own answer: waiting will not fix it, and the owner must approve the update.
    if ($r.migrationsApplied -eq $false) { Line 'Schema needs updating' $false 'migrationsApplied = false: the database is behind this version. The owner approves the update before anything runs it.' }
    elseif ($r.databaseReachable -eq $false) { Line 'Database reachable' $false 'the API cannot open the database: check the SQL Server service and the service account login' }
} catch { Line 'Database and schema ready' $false 'not ready (the API did not answer /health/ready)' }
try { Invoke-WebRequest 'http://localhost:3000' -UseBasicParsing -TimeoutSec 5 | Out-Null; Line 'Screen answers' $true '' } catch { Line 'Screen answers' $false $_.Exception.Message }

# Egypt summer time: GHOST reads the shop's day on the Cairo rules that come with the Windows updates on this PC.
# Deep summer (Jun-Aug) is unambiguously +03:00, so +02:00 there means the PC's time-zone data is out of date.
try {
    $tz = [System.TimeZoneInfo]::FindSystemTimeZoneById('Egypt Standard Time')
    $now = [System.TimeZoneInfo]::ConvertTime([DateTimeOffset]::UtcNow, $tz)
    $summer = ($now.Month -ge 6 -and $now.Month -le 8)
    $good = (-not $summer) -or ($now.Offset.TotalHours -eq 3)
    Line 'Cairo time zone' $good ("{0}, offset now {1}" -f $tz.Id, $now.Offset)
} catch { Line 'Cairo time zone' $false 'no time-zone data for Cairo on this PC: update Windows' }
$installDir = Get-GhostInstallDir
Line 'Install folder' (Test-Path -LiteralPath $installDir) $installDir
$desktopExe = Join-Path $installDir 'app\desktop\GHOST.exe'
$hasDesktop = Test-Path -LiteralPath $desktopExe
Line 'Desktop app' $hasDesktop $(if ($hasDesktop) { 'GHOST.exe' } else { 'not installed (browser version)' })
$desktopDir = [Environment]::GetFolderPath('CommonDesktopDirectory')
$staffLnk = Test-Path -LiteralPath (Join-Path $desktopDir 'GHOST Staff.lnk')
$adminLnk = Test-Path -LiteralPath (Join-Path $desktopDir 'GHOST Admin.lnk')
Line 'Role shortcuts (Staff, Admin)' ($hasDesktop -eq $false -or ($staffLnk -and $adminLnk)) ("Staff=" + $staffLnk + " Admin=" + $adminLnk)
$listen = Get-NetTCPConnection -State Listen -LocalPort 5153,3000 -ErrorAction SilentlyContinue
$wide = $listen | Where-Object { $_.LocalAddress -notin '127.0.0.1','::1' }
Line 'Listening on this PC only' (-not $wide) (($listen | ForEach-Object { "$($_.LocalAddress):$($_.LocalPort)" }) -join ', ')
Write-Host ''; Write-Host $(if ($ok) { 'All checks passed.' } else { "Some checks failed. See $installDir\logs." })

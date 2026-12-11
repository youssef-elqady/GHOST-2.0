<# Proves the installer's decision about a PC that already runs SQL Server.

   Why this file exists: Microsoft's terms for SQL Server 2025 say that installing it on a server or device running an
   earlier supported edition replaces shared files in that edition, that this cannot be switched off, and that
   installing it is consent to those changes in every copy of SQL Server on the machine. A separate GHOSTSQL instance is
   therefore not zero impact, so the installer has to decide from what is actually on the PC and stop when the answer is
   not ours. The decision is one pure function, which is what lets it be proven here without a SQL Server, a Windows
   machine or a real install.

   What is proven here:
     - no SQL Server at all installs GHOSTSQL (the venue PC path, which must stay free of extra questions)
     - GHOSTSQL itself is reused, including on an upgrade
     - the one instance that already holds the GHOST database is reused, and two such instances stop
     - any other instance stops, and the reason names the shared-component replacement
     - an instance that cannot be read stops instead of being assumed safe
     - -SqlInstance naming GHOSTSQL installs or reuses it, and naming anything else stops

   Run on Windows or Linux PowerShell 7:
     pwsh -NoProfile -File scripts/release/tests/Test-InstallerPreflightSql.ps1
   Exit code 0 means the decision matches the contract's case matrix. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$script:failed = 0
function Fail($m) { $script:failed++; Write-Host ("FAIL  " + $m) -ForegroundColor Red }
function Ok($m) { Write-Host ("PASS  " + $m) -ForegroundColor Green }

# ---------------------------------------------------------------- the function under test, taken out of the installer
$src = Get-Content -LiteralPath $installerPath -Raw
$m = [regex]::Match($src, '(?ms)^function\s+Get-SqlInstanceDecision\b.*?^\}')
if (-not $m.Success) { Fail 'the installer no longer defines Get-SqlInstanceDecision'; exit 1 }
Invoke-Expression $m.Value
if (-not (Get-Command Get-SqlInstanceDecision -ErrorAction SilentlyContinue)) { Fail 'Get-SqlInstanceDecision did not load'; exit 1 }
Ok 'Get-SqlInstanceDecision loads out of the installer'

# ---------------------------------------------------------------- instance records the way Get-SqlInstanceFacts returns them
function New-Instance([string]$name, [string]$edition = 'Express Edition', [string]$version = '17.0.1000.9', [bool]$ghost = $false, [bool]$reachable = $true, [string]$problem = '') {
  return [pscustomobject]@{ Instance = $name; Edition = $edition; Version = $version; HasGhostDatabase = $ghost; Reachable = $reachable; Problem = $problem; ServiceStatus = 'Running' }
}

function Check([string]$label, $instances, [string]$requested, [string]$expectAction, [string]$expectInstance, [string]$reasonLike = '') {
  $d = Get-SqlInstanceDecision -Instances $instances -RequestedInstance $requested
  if ($d.Action -ne $expectAction) { Fail "$label : action is '$($d.Action)', expected '$expectAction' ($($d.Reason))"; return }
  if ($expectInstance -and $d.Instance -ne $expectInstance) { Fail "$label : instance is '$($d.Instance)', expected '$expectInstance'"; return }
  if ($reasonLike -and $d.Reason -notlike $reasonLike) { Fail "$label : the reason does not say why: $($d.Reason)"; return }
  Ok "$label -> $($d.Action)$(if ($d.Instance) { " $($d.Instance)" })"
}

# ---------------------------------------------------------------- the venue PC: nothing installed, nothing asked
Check 'a PC with no SQL Server' @() '' 'Install' 'GHOSTSQL' '*No SQL Server*'
Check '-SqlInstance GHOSTSQL on a clean PC' @() 'GHOSTSQL' 'Install' 'GHOSTSQL'

# ---------------------------------------------------------------- our own instance
Check 'GHOSTSQL already there' @((New-Instance 'GHOSTSQL' 'Express Edition' '17.0.1000.9' $true)) '' 'UseExisting' 'GHOSTSQL'
Check 'GHOSTSQL already there, named explicitly' @((New-Instance 'GHOSTSQL' 'Express Edition' '17.0.1000.9' $true)) 'GHOSTSQL' 'UseExisting' 'GHOSTSQL'
Check 'GHOSTSQL exists but cannot be read' @((New-Instance 'GHOSTSQL' 'Express Edition' '17.0.1000.9' $true $false 'login failed')) '' 'Stop' '' '*cannot be read*'

# ---------------------------------------------------------------- a machine that already runs SQL Server
Check 'another instance, no GHOST database' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6')) '' 'Stop' '' '*shared files*'
Check 'another instance, and it holds GHOST' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6' $true)) '' 'UseExisting' 'MSSQLSERVER'
Check 'two instances, one holds GHOST' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6' $true), (New-Instance 'SQLEXPRESS' 'Express Edition' '15.0.2000.5')) '' 'UseExisting' 'MSSQLSERVER'
Check 'two instances, both hold GHOST' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6' $true), (New-Instance 'SQLEXPRESS' 'Express Edition' '15.0.2000.5' $true)) '' 'Stop' '' '*More than one*'
Check 'another instance that cannot be read' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6' $false $false 'cannot connect')) '' 'Stop' '' '*cannot be read*'

# ---------------------------------------------------------------- naming an instance that is not ours
Check '-SqlInstance names another instance' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6')) 'MSSQLSERVER' 'Stop' 'MSSQLSERVER' '*did not install*'
Check '-SqlInstance names something absent' @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6')) 'NOTHERE' 'Stop' '' '*not installed on this PC*'

# ---------------------------------------------------------------- the reason has to carry the argument, not a code
$d = Get-SqlInstanceDecision -Instances @((New-Instance 'MSSQLSERVER' 'Express Edition' '16.0.1000.6')) -RequestedInstance ''
foreach ($needle in 'cannot be switched off', 'consent', 'reviewed plan', 'backup') {
  if ($d.Reason -notlike "*$needle*") { Fail "the stop reason does not mention '$needle': $($d.Reason)" } else { Ok "the stop reason mentions '$needle'" }
}

Write-Host ''
if ($script:failed -gt 0) { Write-Host ("$($script:failed) check(s) failed.") -ForegroundColor Red; exit 1 }
Write-Host 'SQL Server preflight decision: all checks passed.' -ForegroundColor Green
exit 0

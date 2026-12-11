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
foreach ($fn in 'Get-SqlEditionInfo', 'Get-SqlEditionGate', 'Test-SqlEditionOverrideAnswer', 'Get-SqlInstanceDecision') {
  $m = [regex]::Match($src, '(?ms)^function\s+' + $fn + '\b.*?^\}')
  if (-not $m.Success) { Fail "the installer no longer defines $fn"; continue }
  Invoke-Expression $m.Value
  if (-not (Get-Command $fn -ErrorAction SilentlyContinue)) { Fail "$fn did not load" } else { Ok "$fn loads out of the installer" }
}
if ($script:failed -gt 0) { exit 1 }

# ---------------------------------------------------------------- instance records the way Get-SqlInstanceFacts returns them
function New-Instance([string]$name, [string]$edition = 'Express Edition', [string]$version = '17.0.1000.9', [bool]$ghost = $false, [bool]$reachable = $true, [string]$problem = '', [string]$editionId = '-1592396055') {
  return [pscustomobject]@{ Instance = $name; Edition = $edition; EditionId = $editionId; Version = $version; HasGhostDatabase = $ghost; Reachable = $reachable; Problem = $problem; ServiceStatus = 'Running' }
}

function Check([string]$label, $instances, [string]$requested, [string]$expectAction, [string]$expectInstance, [string]$reasonLike = '', [switch]$allowNonProduction) {
  $d = Get-SqlInstanceDecision -Instances $instances -RequestedInstance $requested -AllowNonProductionEdition:$allowNonProduction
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

# ---------------------------------------------------------------- the edition gate on both reuse paths
Check 'GHOSTSQL on Express' @((New-Instance 'GHOSTSQL')) '' 'UseExisting' 'GHOSTSQL'
Check 'GHOSTSQL on Standard' @((New-Instance 'GHOSTSQL' 'Standard Edition (64-bit)' '17.0.1000.9' $true $true '' '-1534726760')) '' 'UseExisting' 'GHOSTSQL'
Check 'GHOSTSQL on Evaluation' @((New-Instance 'GHOSTSQL' 'Enterprise Evaluation Edition (64-bit)' '17.0.1000.9' $true $true '' '610778273')) '' 'Stop' '' '*180*'
Check 'GHOSTSQL on Developer' @((New-Instance 'GHOSTSQL' 'Developer Edition (64-bit)' '17.0.1000.9' $true $true '' '-2117995310')) '' 'Stop' '' '*production environment*'
Check 'GHOST holder on Evaluation' @((New-Instance 'MSSQLSERVER' 'Enterprise Evaluation Edition (64-bit)' '16.0.1000.6' $true $true '' '610778273')) '' 'Stop' '' '*180*'
Check 'GHOST holder on Developer' @((New-Instance 'MSSQLSERVER' 'Developer Edition (64-bit)' '16.0.1000.6' $true $true '' '-2117995310')) '' 'Stop' '' '*production environment*'
Check 'GHOSTSQL on an edition nobody recognises' @((New-Instance 'GHOSTSQL' 'Something New Edition' '18.0.1.0' $true $true '' '123456789')) '' 'Stop' '' '*does not recognise*'
Check 'GHOST holder on an edition nobody recognises' @((New-Instance 'MSSQLSERVER' 'Something New Edition' '18.0.1.0' $true $true '' '')) '' 'Stop' '' '*does not recognise*'

# ---------------------------------------------------------------- the override: switch and typed word together
Check 'Evaluation with the switch' @((New-Instance 'GHOSTSQL' 'Enterprise Evaluation Edition (64-bit)' '17.0.1000.9' $true $true '' '610778273')) '' 'UseExisting' 'GHOSTSQL' '' -allowNonProduction
$d = Get-SqlInstanceDecision -Instances @((New-Instance 'GHOSTSQL' 'Enterprise Evaluation Edition (64-bit)' '17.0.1000.9' $true $true '' '610778273')) -RequestedInstance '' -AllowNonProductionEdition
if (-not $d.AcknowledgeEdition) { Fail 'with the switch on Evaluation the decision does not ask for the typed word' } else { Ok 'with the switch the decision asks for the typed word' }
if ($d.EditionWord -ne 'Enterprise Evaluation') { Fail "the word to type is '$($d.EditionWord)', expected the edition name" } else { Ok "the word to type is the edition name ('$($d.EditionWord)')" }
if ($d.EditionId -ne '610778273') { Fail "the edition id reported is '$($d.EditionId)'" } else { Ok 'the edition id is carried for the log' }

$d = Get-SqlInstanceDecision -Instances @((New-Instance 'GHOSTSQL' 'Developer Edition (64-bit)' '17.0.1000.9' $true $true '' '-2117995310')) -RequestedInstance '' -AllowNonProductionEdition
if ($d.EditionWord -ne 'Developer') { Fail "the word to type on Developer is '$($d.EditionWord)'" } else { Ok "the word to type on Developer is '$($d.EditionWord)'" }

if (Test-SqlEditionOverrideAnswer 'Enterprise Evaluation' 'Enterprise Evaluation') { Ok 'the exact word completes the override' } else { Fail 'the exact word does not complete the override' }
foreach ($wrong in @('', ' ', 'evaluation', 'Enterprise evaluation', 'yes', 'ENTERPRISE EVALUATION')) {
  if (Test-SqlEditionOverrideAnswer $wrong 'Enterprise Evaluation') { Fail "'$wrong' completed the override; only the exact edition name may" } else { Ok "'$wrong' does not complete the override" }
}
if (Test-SqlEditionOverrideAnswer 'anything' '') { Fail 'an empty edition word accepted any answer' } else { Ok 'an empty edition word accepts nothing' }

Write-Host ''
if ($script:failed -gt 0) { Write-Host ("$($script:failed) check(s) failed.") -ForegroundColor Red; exit 1 }
Write-Host 'SQL Server preflight decision: all checks passed.' -ForegroundColor Green
exit 0

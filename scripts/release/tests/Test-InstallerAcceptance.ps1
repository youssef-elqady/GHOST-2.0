<# Proves the acceptance gate in front of the silent SQL Server install.

   Why this file exists: the installer used to pass /IACCEPTSQLSERVERLICENSETERMS to Microsoft's setup with nothing shown
   and no terms document in the package. On an offline venue PC that meant the owner accepting terms he could not read.
   The gate is two pure functions, so both can be proven here without Windows and without a real package.

   What is proven here:
     - a listed document that is present and matches its hash is returned, Listed = $true
     - a listed document that is missing stops the install, naming the file
     - a listed document that does not match the hash stops the install
     - a package with no document at all stops the install
     - a document on disk that the manifest does not list is still used (a package built before this change)
     - only the exact word ACCEPT accepts: Enter, y, yes, accept and AcCePt are all refusals

   Run on Windows or Linux PowerShell 7:
     pwsh -NoProfile -File scripts/release/tests/Test-InstallerAcceptance.ps1
   Exit code 0 means the gate holds. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$script:failed = 0
function Fail($m) { $script:failed++; Write-Host ("FAIL  " + $m) -ForegroundColor Red }
function Ok($m) { Write-Host ("PASS  " + $m) -ForegroundColor Green }

# ---------------------------------------------------------------- the functions under test, taken out of the installer
$src = Get-Content -LiteralPath $installerPath -Raw
foreach ($fn in 'Get-SqlAcceptanceDocument', 'Test-SqlAcceptanceAnswer') {
  $m = [regex]::Match($src, '(?ms)^function\s+' + $fn + '\b.*?^\}')
  if (-not $m.Success) { Fail "the installer no longer defines $fn, so nothing below can be proven"; continue }
  Invoke-Expression $m.Value
  if (-not (Get-Command $fn -ErrorAction SilentlyContinue)) { Fail "$fn is in the installer but did not load" }
  else { Ok "$fn loads out of the installer" }
}
if ($script:failed -gt 0) { Write-Host 'The gate cannot be tested.' -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- a package folder to point the function at
$work = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'ghost-acceptance-' + [guid]::NewGuid().ToString('N'))
$pkg = [IO.Path]::Combine($work, 'pkg')
$prereq = [IO.Path]::Combine($pkg, 'prereq')
New-Item -ItemType Directory -Force -Path $prereq | Out-Null
$docName = 'SQL_Server_2025_Express_License_Terms.pdf'
$docPath = [IO.Path]::Combine($prereq, $docName)
Set-Content -LiteralPath $docPath -Value '%PDF-1.7 test document' -NoNewline
$realHash = (Get-FileHash -LiteralPath $docPath -Algorithm SHA256).Hash.ToLower()
$realBytes = (Get-Item -LiteralPath $docPath).Length

function New-Manifest([string]$file, [string]$hash) {
  if (-not $file) { return [pscustomobject]@{ Prereq = @() } }
  return [pscustomobject]@{ Prereq = @([pscustomobject]@{ file = $file; sha256 = $hash; product = 'SQL Server 2025 Express terms'; bytes = 0 }) }
}

# ---------------------------------------------------------------- a listed document that is right
$r = Get-SqlAcceptanceDocument -PackageDir $pkg -Manifest (New-Manifest $docName $realHash)
if ($r.Problem) { Fail "a correct listed document was refused: $($r.Problem)" }
elseif (-not $r.Listed) { Fail 'a listed document was not reported as listed' }
elseif ($r.Sha256 -ne $realHash) { Fail 'the returned hash is not the file hash' }
elseif ($r.Bytes -ne $realBytes) { Fail 'the returned size is not the file size' }
elseif ($r.Path -ne $docPath) { Fail "the returned path is '$($r.Path)', expected '$docPath'" }
else { Ok 'a listed document that matches its hash is returned with its path, size and hash' }

# ---------------------------------------------------------------- a listed document that is not there
$r = Get-SqlAcceptanceDocument -PackageDir $pkg -Manifest (New-Manifest 'not-here.pdf' $realHash)
if (-not $r.Problem) { Fail 'a manifest entry with no file on disk was accepted' }
elseif ($r.Problem -notlike '*not-here.pdf*') { Fail "the message does not name the missing file: $($r.Problem)" }
else { Ok 'a listed document that is missing stops the install and names the file' }

# ---------------------------------------------------------------- a listed document that is not the pinned one
$r = Get-SqlAcceptanceDocument -PackageDir $pkg -Manifest (New-Manifest $docName ('0' * 64))
if (-not $r.Problem) { Fail 'a document whose hash does not match the manifest was accepted' }
elseif ($r.Problem -notlike '*sha256*') { Fail "the message does not give the hashes: $($r.Problem)" }
else { Ok 'a document that is not the one the package was built with stops the install' }

# ---------------------------------------------------------------- a package with no document at all
Remove-Item -LiteralPath $docPath -Force
$r = Get-SqlAcceptanceDocument -PackageDir $pkg -Manifest (New-Manifest '' '')
if (-not $r.Problem) { Fail 'a package with no terms document was accepted' }
elseif ($r.Problem -notlike '*prereq*') { Fail "the message does not say where the document belongs: $($r.Problem)" }
else { Ok 'a package with no terms document stops the install before anything runs' }

# ---------------------------------------------------------------- an older package: document on disk, not in the manifest
Set-Content -LiteralPath $docPath -Value '%PDF-1.7 older package' -NoNewline
$r = Get-SqlAcceptanceDocument -PackageDir $pkg -Manifest $null
if ($r.Problem) { Fail "a document on disk without a manifest entry was refused: $($r.Problem)" }
elseif ($r.Listed) { Fail 'a document that is not in the manifest was reported as listed' }
elseif ($r.Path -ne $docPath) { Fail 'the document on disk was not the one returned' }
else { Ok 'a package built before this change still shows its document, marked as not listed' }

# ---------------------------------------------------------------- only the exact word accepts
foreach ($a in @('ACCEPT')) {
  if (-not (Test-SqlAcceptanceAnswer $a)) { Fail "'$a' should accept and did not" } else { Ok "'$a' accepts" }
}
foreach ($a in @('', ' ', 'y', 'Y', 'yes', 'accept', 'AcCePt', 'ACCEPT ', ' ACCEPT', 'ok')) {
  if (Test-SqlAcceptanceAnswer $a) { Fail "'$a' accepted; only the exact word ACCEPT may" } else { Ok "'$a' is refused" }
}

Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
Write-Host ''
if ($script:failed -gt 0) { Write-Host ("$($script:failed) check(s) failed.") -ForegroundColor Red; exit 1 }
Write-Host 'Acceptance gate: all checks passed.' -ForegroundColor Green
exit 0

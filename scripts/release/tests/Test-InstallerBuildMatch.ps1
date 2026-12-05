<# Proves the installer cannot report success over a tree it did not replace.

   Why this file exists: on 5 Dec 2026 the installer printed "Done" and the screen kept serving the previous build,
   because a program folder that survived the delete makes Copy-Item copy the new tree INSIDE the old one. The files are
   all there, the services start, and nothing is the new version. The owner has no way to see that from the app.

   What is proven here:
     - Compare-GhostBuild reports nothing for a tree that matches the package
     - it reports the file when the installed build id differs (the "old files kept running" case)
     - it reports the file when the installed tree is missing it
     - a package with no build marker cannot pass quietly: it is reported as unprovable
     - Get-GhostBuildInfo reads build-info.json, and falls back to the folder name when a package has none
     - the installer actually calls the comparison in the copy step and stops on a non-empty answer, and it prints the
       installed build both when the copy lands and in the closing summary
     - scripts/release/build-release.sh writes build-info.json before the manifest, so the manifest covers it

   No Windows, no SQL Server, no package needed. Run on Windows or on Linux with PowerShell 7:
     pwsh -NoProfile -File scripts/release/tests/Test-InstallerBuildMatch.ps1
   Exit code 0 means the copy check is wired and behaves. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$releaseScript = [IO.Path]::Combine($root, 'scripts', 'release', 'build-release.sh')
$script:failed = 0
function Fail($m) { $script:failed++; Write-Host ("FAIL  " + $m) -ForegroundColor Red }
function Ok($m) { Write-Host ("PASS  " + $m) -ForegroundColor Green }

# ---------------------------------------------------------------- the functions under test, taken out of the installer
$src = Get-Content -LiteralPath $installerPath -Raw
foreach ($fn in 'Get-GhostBuildMarker', 'Compare-GhostBuild', 'Get-GhostBuildInfo') {
  $m = [regex]::Match($src, '(?ms)^function\s+' + $fn + '\b.*?^\}')
  if (-not $m.Success) { Fail "the installer no longer defines $fn, so nothing below can be proven"; continue }
  Invoke-Expression $m.Value
  if (-not (Get-Command $fn -ErrorAction SilentlyContinue)) { Fail "$fn is in the installer but did not load" }
  else { Ok "$fn loads out of the installer" }
}
if ($script:failed -gt 0) { Write-Host 'Stopped: the code under test is not there.' -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- fixtures shaped like a real package
function New-MarkerFile([string]$Root, [string]$Rel, [string]$Content) {
  $full = Join-Path $Root $Rel
  $dir = Split-Path -Parent $full
  if ($dir -and -not (Test-Path -LiteralPath $dir)) { [void][IO.Directory]::CreateDirectory($dir) }
  [IO.File]::WriteAllText($full, $Content)
}
function New-Tree([string]$Path) {
  [void][IO.Directory]::CreateDirectory($Path)
  New-MarkerFile $Path 'frontend/.next/BUILD_ID' 'BUILD-A'
  New-MarkerFile $Path 'api/GHOST.API.dll' 'API-A'
  New-MarkerFile $Path 'desktop/GHOST.exe' 'DESKTOP-A'
  New-MarkerFile $Path 'installer/Install-GHOST.ps1' 'INSTALLER-A'
}
function New-EmptyDir([string]$Path) { [void][IO.Directory]::CreateDirectory($Path) }

$tmp = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'ghost-buildmatch-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tmp)
try {
  # ---------------------------------------------------------------- 1. a copy that landed
  $pkg = [IO.Path]::Combine($tmp, 'pkg')
  $app = [IO.Path]::Combine($tmp, 'app')
  New-Tree $pkg
  New-Tree $app
  $bad = @(Compare-GhostBuild -PackageDir $pkg -InstallDir $app)
  if ($bad.Count -eq 0) { Ok 'a tree that matches the package reports nothing' }
  else { Fail ("a matching tree was reported as broken: " + (($bad | ForEach-Object { $_.Path }) -join ', ')) }

  # ---------------------------------------------------------------- 2. the old files kept running
  New-MarkerFile $app 'frontend/.next/BUILD_ID' 'BUILD-OLD'
  $bad = @(Compare-GhostBuild -PackageDir $pkg -InstallDir $app)
  $hit = @($bad | Where-Object { $_.Path -eq 'frontend/.next/BUILD_ID' })
  if ($bad.Count -eq 1 -and $hit.Count -eq 1 -and $hit[0].Problem -match 'not the one in the package') {
    Ok 'an installed build id that differs from the package is reported'
  } else { Fail ("a stale build id was not reported the way it should be: " + (($bad | ForEach-Object { "$($_.Path) $($_.Problem)" }) -join '; ')) }
  New-MarkerFile $app 'frontend/.next/BUILD_ID' 'BUILD-A'

  # ---------------------------------------------------------------- 3. a file the copy never wrote
  $missing = Join-Path $app 'api/GHOST.API.dll'
  [IO.File]::Delete($missing)
  $bad = @(Compare-GhostBuild -PackageDir $pkg -InstallDir $app)
  $hit = @($bad | Where-Object { $_.Path -eq 'api/GHOST.API.dll' })
  if ($bad.Count -eq 1 -and $hit.Count -eq 1 -and $hit[0].Problem -match 'not in the installed folder') {
    Ok 'a marker missing from the installed folder is reported'
  } else { Fail ("a missing marker was not reported the way it should be: " + (($bad | ForEach-Object { "$($_.Path) $($_.Problem)" }) -join '; ')) }
  New-MarkerFile $app 'api/GHOST.API.dll' 'API-A'

  # ---------------------------------------------------------------- 4. nothing to compare against
  $emptyPkg = [IO.Path]::Combine($tmp, 'pkg-empty')
  New-EmptyDir $emptyPkg
  $bad = @(Compare-GhostBuild -PackageDir $emptyPkg -InstallDir $app)
  if ($bad.Count -eq 1 -and $bad[0].Problem -match 'cannot be proven') {
    Ok 'a package with no build marker fails instead of passing quietly'
  } else { Fail ("a package with no marker was not reported as unprovable: " + (($bad | ForEach-Object { $_.Problem }) -join '; ')) }

  # ---------------------------------------------------------------- 5. which build is this
  $withInfo = [IO.Path]::Combine($tmp, 'GHOST-Release-20261205-abcdef1')
  New-EmptyDir $withInfo
  [IO.File]::WriteAllText((Join-Path $withInfo 'build-info.json'), '{"commit":"abcdef1234567890abcdef1234567890abcdef12","short":"abcdef1","version":"20261205-abcdef1","builtAt":"2026-12-05T04:00:00Z"}')
  $info = Get-GhostBuildInfo $withInfo
  if ($info.Commit -eq 'abcdef1234567890abcdef1234567890abcdef12' -and $info.Version -eq '20261205-abcdef1' -and $info.BuiltAt -eq '2026-12-05T04:00:00Z') {
    Ok 'build-info.json is read: commit, version and build time'
  } else { Fail ("build-info.json was not read: commit '$($info.Commit)' version '$($info.Version)' builtAt '$($info.BuiltAt)'") }

  $noInfo = [IO.Path]::Combine($tmp, 'GHOST-Release-20261205-2d8dd68')
  New-EmptyDir $noInfo
  $info = Get-GhostBuildInfo $noInfo
  if ($info.Commit -eq '2d8dd68' -and $info.Version -eq 'GHOST-Release-20261205-2d8dd68') {
    Ok 'a package with no build-info.json falls back to the commit in its folder name'
  } else { Fail ("the folder name fallback gave commit '$($info.Commit)' version '$($info.Version)'") }

  $junk = [IO.Path]::Combine($tmp, 'GHOST-Release-20261205-deadbee')
  New-EmptyDir $junk
  [IO.File]::WriteAllText((Join-Path $junk 'build-info.json'), 'not json at all')
  $info = Get-GhostBuildInfo $junk
  if ($info.Commit -eq 'deadbee') { Ok 'a damaged build-info.json does not stop the install: it falls back to the folder name' }
  else { Fail ("a damaged build-info.json gave commit '$($info.Commit)' instead of the folder name answer") }
}
finally {
  try { [IO.Directory]::Delete($tmp, $true) } catch { }
}

# ---------------------------------------------------------------- the wiring, read out of the sources
if ($src -match '(?s)Compare-GhostBuild -PackageDir \$pkg -InstallDir \$app.{0,400}?throw \(') {
  Ok 'the copy step compares the installed tree against the package and stops when they differ'
} else { Fail 'the installer never compares the copied tree against the package, so a stale install would still print Done' }

$installedMentions = ([regex]::Matches($src, 'Installed build:')).Count
if ($installedMentions -ge 2) { Ok "the installer prints which build is installed ($installedMentions places: copy step and closing summary)" }
else { Fail "the installer mentions 'Installed build:' $installedMentions time(s); it must print it when the copy lands and in the closing summary" }

if ((Test-Path -LiteralPath $releaseScript)) {
  $rel = Get-Content -LiteralPath $releaseScript -Raw
  $infoAt = $rel.IndexOf('build-info.json')
  $sumsAt = $rel.IndexOf('SHA256SUMS.txt')
  if ($infoAt -ge 0 -and $sumsAt -gt $infoAt) { Ok 'build-release.sh writes build-info.json before the manifest, so the manifest covers it' }
  elseif ($infoAt -lt 0) { Fail 'build-release.sh does not write build-info.json, so a shipped package cannot say which build it is' }
  else { Fail 'build-release.sh writes build-info.json after the manifest, so the file ships unverified' }
} else { Fail "cannot find $releaseScript" }

Write-Host ''
if ($script:failed -gt 0) { Write-Host ("FAILED: $($script:failed) check(s).") -ForegroundColor Red; exit 1 }
Write-Host 'PASSED: the copy is compared against the package, and the installed build is named.' -ForegroundColor Green
exit 0

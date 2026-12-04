<# Proves the installer can handle its own real package, where the Next.js build contains folders with square brackets in
   their names: frontend\.next\server\app\admin\debts\[recordId]\page.js and 58 more.

   Why this file exists: on the first real package the installer reported "115 package file(s) are damaged or missing" and
   stopped at step 1/9. Nothing was damaged. Test-Path and Get-FileHash read [recordId] as a wildcard, so the file was not
   found, and copying the folder again could never fix it. -LiteralPath is the fix, and the same trap sits on every other
   path-taking cmdlet in deploy\ and scripts\release, so this file checks all of them, not only the checksum loop.

   What is proven here (PowerShell 7.4.6 on Linux, same wildcard engine as Windows PowerShell 5.1 for these cmdlets):
     - Test-PackageFiles verifies a tree that contains [recordId] folders: clean, corrupted, missing file, no manifest
     - a real Copy-Item -LiteralPath -Recurse copy keeps the bracketed file, and the copy verifies clean
     - Remove-GhostTree deletes a copied tree that contains bracketed folders
     - no path-taking cmdlet in deploy\ is left taking a variable path without -LiteralPath
     - the installer and the uninstaller no longer delete a program tree with Remove-Item -Recurse

   What stays unproven here: the Windows PowerShell 5.1 bug where Remove-Item -Recurse itself fails on bracketed children
   (it does not reproduce on 7). That is why the delete path uses [IO.Directory]::Delete instead of Remove-Item -Recurse,
   so the 5.1 bug cannot be reached at all.

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerPackageCheck.ps1
   Exit code 0 means the package check and the bracket handling are sound. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$uninstallPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Uninstall-GHOST.ps1')
$script:failed = 0
function Fail($m) { $script:failed++; Write-Host ("FAIL  " + $m) -ForegroundColor Red }
function Ok($m) { Write-Host ("PASS  " + $m) -ForegroundColor Green }

# ---------------------------------------------------------------- the functions under test, taken out of the installer
$src = Get-Content -LiteralPath $installerPath -Raw
foreach ($fn in 'Test-PackageFiles', 'Remove-GhostTree') {
  $m = [regex]::Match($src, '(?ms)^function\s+' + $fn + '\b.*?^\}')
  if (-not $m.Success) { Fail "the installer no longer defines $fn, so nothing below can be proven"; continue }
  Invoke-Expression $m.Value
  if (-not (Get-Command $fn -ErrorAction SilentlyContinue)) { Fail "$fn is in the installer but did not load" }
  else { Ok "$fn loads out of the installer" }
}
if ($script:failed -gt 0) { Write-Host 'Stopped: the code under test is not there.' -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- a package shaped like the real one
function New-Fixture([string]$Path) {
  $bracket = 'frontend/.next/server/app/admin/debts/[recordId]'
  [void][IO.Directory]::CreateDirectory([IO.Path]::Combine($Path, $bracket))
  [IO.File]::WriteAllText([IO.Path]::Combine($Path, $bracket, 'page.js'), 'export default 1;')
  [IO.File]::WriteAllText([IO.Path]::Combine($Path, 'frontend', 'plain.js'), 'console.log(1);')
  $lines = @()
  foreach ($f in ($bracket + '/page.js'), 'frontend/plain.js') {
    $h = (Get-FileHash -LiteralPath ([IO.Path]::Combine($Path, $f)) -Algorithm SHA256).Hash.ToLower()
    $lines += ($h + '  ./' + $f)          # same shape as the real SHA256SUMS.txt: hash, two spaces, ./relative/path
  }
  [IO.File]::WriteAllLines([IO.Path]::Combine($Path, 'SHA256SUMS.txt'), $lines)
}

$tmp = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'ghost-pkgcheck-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tmp)
try {

  $pkg = [IO.Path]::Combine($tmp, 'clean')
  New-Fixture $pkg
  $r = Test-PackageFiles -PackageDir $pkg
  if (-not $r.Present) { Fail 'a package with a SHA256SUMS.txt was reported as having no manifest' }
  elseif ($r.Checked -ne 2) { Fail "expected 2 files checked, got $($r.Checked)" }
  elseif ($r.Bad -ne 0) { Fail "a whole package with a [recordId] folder was reported damaged: $($r.BadFiles -join ', ')" }
  else { Ok 'a package containing a [recordId] folder verifies clean (2 files, 0 damaged)' }

  # a damaged file is still caught, so the fix did not turn the check into a rubber stamp
  [IO.File]::WriteAllText([IO.Path]::Combine($pkg, 'frontend', 'plain.js'), 'tampered')
  $r = Test-PackageFiles -PackageDir $pkg
  if ($r.Bad -ne 1) { Fail "a tampered file was not reported (Bad = $($r.Bad))" }
  elseif (-not ($r.BadFiles -contains 'frontend/plain.js')) { Fail "the tampered file was not named: $($r.BadFiles -join ', ')" }
  else { Ok 'a tampered file is still reported, by name' }

  # and so is a missing bracketed file
  $pkg2 = [IO.Path]::Combine($tmp, 'missing')
  New-Fixture $pkg2
  [IO.File]::Delete([IO.Path]::Combine($pkg2, 'frontend/.next/server/app/admin/debts/[recordId]/page.js'))
  $r = Test-PackageFiles -PackageDir $pkg2
  if ($r.Bad -ne 1) { Fail "a deleted [recordId] file was not reported (Bad = $($r.Bad))" }
  elseif (-not ($r.BadFiles -contains 'frontend/.next/server/app/admin/debts/[recordId]/page.js')) { Fail "the missing bracketed file was not named: $($r.BadFiles -join ', ')" }
  else { Ok 'a missing [recordId] file is reported, by name' }

  $empty = [IO.Path]::Combine($tmp, 'nomanifest')
  [void][IO.Directory]::CreateDirectory($empty)
  $r = Test-PackageFiles -PackageDir $empty
  if ($r.Present) { Fail 'a folder without SHA256SUMS.txt was reported as having one' }
  else { Ok 'no manifest means no claim of verification (Present = false)' }

  # ---------------------------------------------------------------- the copy the installer really does
  $src = [IO.Path]::Combine($tmp, 'copytest', 'src')
  $dst = [IO.Path]::Combine($tmp, 'copytest', 'dst')
  New-Fixture $src
  [void][IO.Directory]::CreateDirectory($dst)
  Copy-Item -LiteralPath ([IO.Path]::Combine($src, 'frontend')) -Destination ([IO.Path]::Combine($dst, 'frontend')) -Recurse
  Copy-Item -LiteralPath ([IO.Path]::Combine($src, 'SHA256SUMS.txt')) -Destination ([IO.Path]::Combine($dst, 'SHA256SUMS.txt'))
  $copied = [IO.Path]::Combine($dst, 'frontend/.next/server/app/admin/debts/[recordId]/page.js')
  if (-not (Test-Path -LiteralPath $copied)) { Fail 'the bracketed file did not survive the copy into the program folder' }
  else { Ok 'Copy-Item -LiteralPath -Recurse keeps the [recordId] file' }
  $r = Test-PackageFiles -PackageDir $dst
  if ($r.Bad -ne 0) { Fail "the copied tree does not verify: $($r.BadFiles -join ', ')" }
  else { Ok 'the copied tree verifies clean' }

  # deleting a copied program tree is what reinstall and uninstall do, and it must leave nothing behind
  [void](Remove-GhostTree ([IO.Path]::Combine($dst, 'frontend')))
  if (Test-Path -LiteralPath ([IO.Path]::Combine($dst, 'frontend'))) {
    $left = @(Get-ChildItem -LiteralPath ([IO.Path]::Combine($dst, 'frontend')) -Recurse -Force).Count
    Fail "the program folder was not fully deleted, $left item(s) left behind"
  } else { Ok 'Remove-GhostTree deletes a program folder containing [recordId] subfolders, leaving nothing' }

  # ---------------------------------------------------------------- the delete reports whether it worked
  $ro = [IO.Path]::Combine($tmp, 'readonly')
  [void][IO.Directory]::CreateDirectory([IO.Path]::Combine($ro, 'frontend/.next/server/app/admin/debts/[recordId]'))
  $roFile = [IO.Path]::Combine($ro, 'frontend/.next/server/app/admin/debts/[recordId]/page.js')
  [IO.File]::WriteAllText($roFile, 'export default 1;')
  [IO.File]::SetAttributes($roFile, [IO.FileAttributes]::ReadOnly)
  $result = Remove-GhostTree ([IO.Path]::Combine($ro, 'frontend'))
  if (-not $result) { Fail 'a tree holding a read-only file inside a [recordId] folder could not be deleted' }
  elseif (Test-Path -LiteralPath ([IO.Path]::Combine($ro, 'frontend'))) { Fail 'the read-only tree is still there after a reported success' }
  else { Ok 'a read-only file inside a [recordId] folder does not stop the delete, and the answer is $true' }
  # A read-only DIRECTORY inside the tree is the case the attribute sweep exists for: without the sweep the .NET delete
  # fails on the first file inside it (proven on PowerShell 7 here, and the same shape as Windows' read-only folders).
  $rodir = [IO.Path]::Combine($tmp, 'readonlydir')
  $rodirLeaf = [IO.Path]::Combine($rodir, 'frontend/.next/app/[recordId]')
  [void][IO.Directory]::CreateDirectory($rodirLeaf)
  [IO.File]::WriteAllText([IO.Path]::Combine($rodirLeaf, 'page.js'), 'x')
  $unixModeApi = $null
  try { $unixModeApi = [IO.File].GetMethod('SetUnixFileMode', [type[]]@([string], [IO.UnixFileMode])) } catch { }
  if ($unixModeApi) { [IO.File]::SetUnixFileMode($rodirLeaf, [IO.UnixFileMode]'UserRead, UserExecute') }
  else { (New-Object IO.DirectoryInfo $rodirLeaf).Attributes = [IO.FileAttributes]::ReadOnly }
  $result = Remove-GhostTree ([IO.Path]::Combine($rodir, 'frontend'))
  if (-not $result) { Fail 'a read-only directory inside the tree stopped the delete' }
  elseif (Test-Path -LiteralPath ([IO.Path]::Combine($rodir, 'frontend'))) { Fail 'the read-only directory tree is still there after a reported success' }
  else { Ok 'a read-only directory inside the tree does not stop the delete (the attribute sweep earns its place)' }

  if (-not (Remove-GhostTree ([IO.Path]::Combine($tmp, 'never-existed')))) { Fail 'deleting a path that is not there did not report success' }
  else { Ok 'deleting a path that is not there reports success (nothing left behind)' }

  # A delete that cannot finish must say so, because the callers print money statements ("Backups deleted") on success.
  $locked = [IO.Path]::Combine($tmp, 'locked')
  [void][IO.Directory]::CreateDirectory([IO.Path]::Combine($locked, 'keep'))
  $lockedFile = [IO.Path]::Combine($locked, 'keep', 'open.bak')
  [IO.File]::WriteAllText($lockedFile, 'x')
  $unixMode = $null
  try { $unixMode = [IO.File].GetMethod('SetUnixFileMode', [type[]]@([string], [IO.UnixFileMode])) } catch { }
  if ($unixMode) {
    # Linux and macOS: a directory without the write bit cannot have its children removed.
    [IO.File]::SetUnixFileMode($locked, [IO.UnixFileMode]'UserRead, UserExecute')
  } else {
    # Windows: an open handle with no sharing blocks the delete of the file and of its folder.
    $stream = [IO.File]::Open($lockedFile, 'Open', 'Read', 'None')
  }
  try {
    $result = Remove-GhostTree $locked
    if ($result) { Fail 'a folder that could not be emptied was reported as deleted' }
    elseif (-not (Test-Path -LiteralPath $locked)) { Fail 'the locked folder vanished, so this case proved nothing' }
    else { Ok 'a folder that cannot be emptied reports $false and stays where it is' }
  } finally {
    if ($unixMode) { [IO.File]::SetUnixFileMode($locked, [IO.UnixFileMode]'UserRead, UserWrite, UserExecute') }
    else { $stream.Dispose() }
  }

  # The callers must look at that answer instead of announcing success.
  foreach ($p in $installerPath, $uninstallPath) {
    $leaf = Split-Path -Leaf $p
    $lines = @(Get-Content -LiteralPath $p)
    $bare = @($lines | Where-Object { $_.Trim() -match '^Remove-GhostTree\s' })
    if ($bare.Count -gt 0) { Fail "$leaf calls Remove-GhostTree without looking at the answer: $($bare[0].Trim())" }
    else { Ok "$leaf checks the answer of every Remove-GhostTree call" }
  }
  foreach ($p in $installerPath, $uninstallPath) {
    $leaf = Split-Path -Leaf $p
    if (-not (Select-String -LiteralPath $p -Pattern '-not \(Remove-GhostTree|if \(Remove-GhostTree' -Quiet)) {
      Fail "$leaf does not branch on the result of Remove-GhostTree"
    } else { Ok "$leaf branches on the result of Remove-GhostTree" }
  }

  # ---------------------------------------------------------------- every path-taking cmdlet in deploy\
  $cmdlets = 'Test-Path', 'Get-FileHash', 'Get-ChildItem', 'Copy-Item', 'Move-Item', 'Remove-Item', 'Rename-Item',
             'Get-Item', 'Get-Content', 'Set-Content', 'Add-Content', 'Resolve-Path', 'Set-Location'
  # Registry paths are not filesystem paths, so wildcard brackets do not apply to them.
  $allow = @('$regPath')
  $flags = 0
  Get-ChildItem -LiteralPath ([IO.Path]::Combine($root, 'deploy')) -Recurse -Filter '*.ps1' | ForEach-Object {
    $file = $_.FullName
    $n = 0
    foreach ($line in (Get-Content -LiteralPath $file)) {
      $n++
      $t = $line.Trim()
      if ($t.StartsWith('#')) { continue }
      if ($t.Contains('-LiteralPath')) { continue }
      $allowed = $false
      foreach ($a in $allow) { if ($t.Contains($a)) { $allowed = $true } }
      if ($allowed) { continue }
      foreach ($c in $cmdlets) {
        if ([regex]::IsMatch($t, '\b' + $c + '\s+(\$[A-Za-z_]|\("\$|\(\s*Join-Path\b)')) {
          $flags++
          Fail ("{0}:{1} takes a variable path without -LiteralPath: {2}" -f $file.Substring($root.Length + 1), $n, $t)
          break
        }
      }
    }
  }
  if ($flags -eq 0) { Ok 'no cmdlet in deploy\ takes a variable path without -LiteralPath (registry paths aside)' }

  # ---------------------------------------------------------------- the program tree is never deleted with Remove-Item -Recurse
  foreach ($p in $installerPath, $uninstallPath) {
    $n = 0
    $bad = 0
    foreach ($line in (Get-Content -LiteralPath $p)) {
      $n++
      if ($line.Trim().StartsWith('#')) { continue }
      if ($line -match 'Remove-Item\b' -and $line -match '-Recurse') { $bad++; Fail ("{0}:{1} still deletes a tree with Remove-Item -Recurse: {2}" -f (Split-Path -Leaf $p), $n, $line.Trim()) }
    }
    if ($bad -eq 0) { Ok "$(Split-Path -Leaf $p) does not delete a tree with Remove-Item -Recurse" }
  }

} finally {
  [void](Remove-GhostTree $tmp)
}

Write-Host ''
if ($script:failed -gt 0) { Write-Host ("$($script:failed) check(s) failed.") -ForegroundColor Red; exit 1 }
Write-Host 'All package-check and bracket-path checks passed.' -ForegroundColor Green
exit 0

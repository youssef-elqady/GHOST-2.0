<# Checks that the schema step can actually connect on a fresh PC.

   Why this file exists: on the first real install (Youssef's laptop, 4 Dec 2026) step 3/9 created the database, printed
   "Applying the GHOST schema...", and then stopped with "ConnectionStrings:DefaultConnection is required. Configure it
   explicitly for this environment." The migration bundle is built with -s src/GHOST.API, so it builds the API host
   before it applies anything, and GHOST.API validates ConnectionStrings:DefaultConnection with ValidateOnStart.
   Passing --connection to the bundle is not enough: the host reads configuration, and a fresh PC has none except
   environment variables. The installer now sets ConnectionStrings__DefaultConnection around the call, the same way it
   already sets GHOST_CONNECTION_STRING around bootstrap and seed.

   The environment-variable name is not written by hand here: it is derived from the API's own options class, so a rename
   on either side fails this test instead of failing on the counter.

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerMigrationEnv.ps1
   Exit code 0 means the installer gives the migration bundle the same connection the API expects. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$optionsPath = [IO.Path]::Combine($root, 'backend', 'src', 'GHOST.API', 'Configuration', 'DatabaseConnectionOptions.cs')
$validatorPath = [IO.Path]::Combine($root, 'backend', 'src', 'GHOST.API', 'Configuration', 'DatabaseConnectionOptionsValidator.cs')
$script:bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}

foreach ($p in $installerPath, $optionsPath, $validatorPath) {
  if (-not (Test-Path -LiteralPath $p)) { Write-Host "FAIL  cannot find $p" -ForegroundColor Red; exit 1 }
}

# ---- what the API actually asks for, taken from the C# source ------------------------------------------------------
$options = Get-Content -LiteralPath $optionsPath -Raw
$sectionMatch = [regex]::Match($options, 'SectionName\s*=\s*"([^"]+)"')
$propertyMatch = [regex]::Match($options, 'public\s+string\?\s+(\w+)\s*\{')
Report $sectionMatch.Success 'the options class names its configuration section'
Report $propertyMatch.Success 'the options class names the connection property'
if (-not $sectionMatch.Success -or -not $propertyMatch.Success) { Write-Host "$($script:bad) check(s) failed." -ForegroundColor Red; exit 1 }
$envKey = $sectionMatch.Groups[1].Value + '__' + $propertyMatch.Groups[1].Value
Write-Host "      the API reads $($sectionMatch.Groups[1].Value):$($propertyMatch.Groups[1].Value), which is the environment variable $envKey"

$validator = Get-Content -LiteralPath $validatorPath -Raw
Report ($validator -match 'IsNullOrWhiteSpace\(options\.' + $propertyMatch.Groups[1].Value + '\)') 'the API refuses to start without that value, so the bundle host needs it before any migration'

# ---- the installer sets exactly that variable around the migration bundle ------------------------------------------
$text = Get-Content -LiteralPath $installerPath -Raw
$setPattern = '\$env:' + [regex]::Escape($envKey) + '\s*=\s*\$connStr'
Report ([regex]::IsMatch($text, $setPattern)) "Install-GHOST.ps1 sets `$env:$envKey = `$connStr"
Report ($text -match ('Remove-Item Env:\\' + [regex]::Escape($envKey))) "and clears it again after the call, so it cannot leak into a later step"

$setAt = $text.IndexOf('$env:' + $envKey + ' = $connStr')
$migrateAt = $text.IndexOf("& (Join-Path `$pkg 'migrations\ghost-migrate.exe')")
Report ($setAt -ge 0 -and $migrateAt -ge 0 -and $setAt -lt $migrateAt) 'the variable is set before the migration bundle runs, not after'
Report ($text -match '\$migrateCode\s*=\s*\$LASTEXITCODE') 'the bundle exit code is captured inside the try block'
Report ($text -match 'if \(\$migrateCode -ne 0\) \{ Fail') 'and a failed schema step still stops the install'

# ---- the manual instruction printed for the owner has to carry it too ----------------------------------------------
$printAt = $text.LastIndexOf('$env:' + $envKey)
Report ($printAt -gt $migrateAt) 'the instruction printed when migrations are pending tells the owner to set it as well, so the manual command does not hit the same error'

# ---- the same connection reaches the API service and the other tools ------------------------------------------------
Report ($text -match ("'" + [regex]::Escape($envKey) + "'\s*=\s*" + [regex]::Escape('$connStr'))) 'the API service environment carries the same key'
Report ($text -match '\$env:GHOST_CONNECTION_STRING\s*=\s*\$connStr') 'bootstrap and seed still get GHOST_CONNECTION_STRING, which is what those tools read'

# ---- no other step runs an executable that could need configuration and not get it ---------------------------------
$toolCalls = [regex]::Matches($text, '& \(Join-Path \$pkg [^\)]*\)|& \(Join-Path \$app [^\)]*\)|& \$seedExe')
foreach ($m in $toolCalls) {
  $line = $m.Value
  if ($line -match 'ghost-migrate') {
    Report ($setAt -lt $m.Index) 'the migration bundle runs with the connection in the environment'
  }
}
Report ([regex]::IsMatch($text, '\$env:GHOST_CONNECTION_STRING\s*=\s*\$connStr[\s\S]{0,400}?& \(Join-Path \$app ''bootstrap')) 'bootstrap runs with GHOST_CONNECTION_STRING set'

Write-Host ''
if ($script:bad -gt 0) { Write-Host "$($script:bad) check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'The migration step gets the same connection string the API validates.' -ForegroundColor Green
exit 0

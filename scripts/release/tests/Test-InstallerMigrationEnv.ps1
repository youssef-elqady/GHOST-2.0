<# Checks that the schema step can connect on a fresh PC, and that nothing else the API insists on can block it.

   Why this file exists: on the first real install (Youssef's laptop, 4 Dec 2026) step 3/9 created the database, printed
   "Applying the GHOST schema...", and stopped with "ConnectionStrings:DefaultConnection is required. Configure it
   explicitly for this environment." ghost-migrate.exe is an EF migration bundle built with -s src/GHOST.API, so running
   it builds the API host first, and GHOST.API validates its settings at startup with ValidateOnStart: the connection
   string AND four Authentication:Jwt values. The bundle's --connection never reaches the host's configuration, and a
   fresh PC has no appsettings.json beside the bundle. deploy\installer\Apply-Migrations.ps1 now supplies exactly the
   settings the API validates, and both the installer and the printed "apply the pending migrations" line use it.

   The required keys are not listed by hand: they are read out of the API's own validators, so adding a validator or
   renaming a setting fails this test instead of failing on the counter.

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerMigrationEnv.ps1
   Exit code 0 means the migration step gets everything the API host validates. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')
$installerPath = [IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1')
$migrateScript = [IO.Path]::Combine($root, 'deploy', 'installer', 'Apply-Migrations.ps1')
$apiDir = [IO.Path]::Combine($root, 'backend', 'src', 'GHOST.API')
$buildScript = [IO.Path]::Combine($root, 'scripts', 'release', 'build-release.sh')
$script:bad = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}
foreach ($p in $installerPath, $migrateScript, $buildScript) {
  if (-not (Test-Path -LiteralPath $p)) { Write-Host "FAIL  cannot find $p" -ForegroundColor Red; exit 1 }
}

# ---- every setting the API validates at startup, read from the C# source --------------------------------------------
$validators = @(Get-ChildItem -LiteralPath $apiDir -Recurse -Filter '*Validator.cs')
Report ($validators.Count -gt 0) "found $($validators.Count) options validator(s) in the API"
$required = @()
foreach ($v in $validators) {
  $text = Get-Content -LiteralPath $v.FullName -Raw
  foreach ($m in [regex]::Matches($text, '(\w+)\.SectionName\}:(\w+)')) {
    $className = $m.Groups[1].Value
    $property = $m.Groups[2].Value
    $classFile = @(Get-ChildItem -LiteralPath $apiDir -Recurse -Filter "$className.cs") | Select-Object -First 1
    if (-not $classFile) { Report $false "cannot find the options class $className for $($v.Name)"; continue }
    $classText = Get-Content -LiteralPath $classFile.FullName -Raw
    $section = [regex]::Match($classText, 'SectionName\s*=\s*"([^"]+)"').Groups[1].Value
    if (-not $section) { Report $false "$className does not name its section"; continue }
    $key = ($section -replace ':', '__') + '__' + $property
    $required += $key
  }
}
$required = @($required | Sort-Object -Unique)
Report ($required.Count -gt 0) "the API validates $($required.Count) setting(s): $($required -join ', ')"

# ---- Apply-Migrations.ps1 supplies every one of them ---------------------------------------------------------------
$scriptText = Get-Content -LiteralPath $migrateScript -Raw
foreach ($key in $required) {
  Report ([regex]::IsMatch($scriptText, "'" + [regex]::Escape($key) + "'\s*=")) "Apply-Migrations.ps1 sets $key"
}
Report ($scriptText -match 'foreach \(\$k in \$settings\.Keys\) \{ Set-Item') 'it sets them as process environment variables, which is the only configuration a fresh PC has'
Report ($scriptText -match 'finally \{[\s\S]*?Remove-Item -Path "Env:') 'it clears them again in a finally block, because the installer runs in the same process'
Report ($scriptText -match '& \$MigratorPath --connection \$Connection') 'it runs the bundle with --connection, which is what tells the bundle where to apply'
Report ($scriptText -match 'exit \$code') 'it passes the bundle exit code back to the caller'

# ---- the installer and the printed instruction both use it ---------------------------------------------------------
$installerText = Get-Content -LiteralPath $installerPath -Raw
Report ($installerText -match "Apply-Migrations\.ps1'\) -MigratorPath") 'step 3/9 runs the schema through Apply-Migrations.ps1'
Report (-not [regex]::IsMatch($installerText, '&\s*\(Join-Path \$pkg ''migrations\\ghost-migrate\.exe''\)')) 'and no longer calls the bundle directly'
$printLine = [regex]::Matches($installerText, 'Apply-Migrations\.ps1')
Report ($printLine.Count -ge 2) 'the line printed when migrations are pending uses it too, so the owner does not hit the same error by hand'
Report ($installerText -match ("'ConnectionStrings__DefaultConnection'\s*=\s*" + [regex]::Escape('$connStr'))) 'the API service environment still carries the connection string'
Report ((Get-Content -LiteralPath $buildScript -Raw) -match 'cp "\$ROOT"/deploy/installer/\*') 'the release build copies the whole installer folder, so the new file ships'

# ---- a real run of the script, with a stand-in for the bundle ------------------------------------------------------
# Windows cannot run a shell stand-in, so this part only proves the mechanics on Linux/macOS. What it proves is real
# there: the settings reach the child process, the parent environment is left clean, and the exit code comes back.
if ([Environment]::OSVersion.Platform -ne 'Win32NT') {
  $tmp = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'ghost-migrateenv-' + [guid]::NewGuid().ToString('N'))
  [void][IO.Directory]::CreateDirectory($tmp)
  $fake = [IO.Path]::Combine($tmp, 'ghost-migrate')
  $seen = [IO.Path]::Combine($tmp, 'seen.txt')
  [IO.File]::WriteAllText($fake, "#!/bin/sh`nenv | grep -E '^(ConnectionStrings__DefaultConnection|Authentication__Jwt__)' | sort > '$seen'`nexit 7`n")
  & chmod +x $fake
  & $migrateScript -MigratorPath $fake -Connection 'Server=(local)\GHOSTSQL;Database=GHOST;Integrated Security=True;TrustServerCertificate=True'
  $code = $LASTEXITCODE
  $lines = @(Get-Content -LiteralPath $seen)
  Report ($code -eq 7) "the bundle's exit code comes back unchanged (got $code)"
  Report (@($lines | Where-Object { $_ -like 'ConnectionStrings__DefaultConnection=*GHOST*' }).Count -eq 1) 'the child process saw the real connection string'
  foreach ($key in $required) {
    Report (@($lines | Where-Object { $_ -like "$key=*" }).Count -eq 1) "the child process saw $key"
  }
  Report (-not [Environment]::GetEnvironmentVariable('ConnectionStrings__DefaultConnection')) 'nothing was left in the parent environment afterwards'
  [void](Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue)
} else {
  Write-Host 'SKIP  the live run of Apply-Migrations.ps1 needs a shell stand-in; it is proven on Linux/macOS only' -ForegroundColor Yellow
}

Write-Host ''
if ($script:bad -gt 0) { Write-Host "$($script:bad) check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'The migration step gets every setting the API host validates.' -ForegroundColor Green
exit 0

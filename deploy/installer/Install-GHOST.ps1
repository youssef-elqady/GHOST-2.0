<#
 GHOST production installer for ONE Windows PC (localhost only). Run via Install-GHOST.cmd (right click, Run as administrator).
 Safe by design:
   * never touches an existing database: an upgrade reuses it read-only, and a database that is not part of an existing GHOST install stops the installer (see -UseExistingDatabase)
   * creates a NEW empty database only after you type the confirmation phrase
   * never opens a network port: API and screen listen on this PC only
 Re-running is safe: files and services are refreshed, secrets and data are kept.
#>
[CmdletBinding()]
param(
  [string]$InstallDir = 'C:\GHOST',
  [string]$DataBackupDir = 'C:\GHOST\backups',
  [string]$ExternalBackupDir,
  [string]$ExternalDriveId,
  [string]$SqlInstance,                 # e.g. GHOSTSQL or MSSQLSERVER. Default: detect, or install SQL Express from prereq\
  [string]$DatabaseName = 'GHOST',
  [switch]$UseExistingDatabase,         # the database already exists and was prepared by the owner: no create, no migrate
  [switch]$NoAutoOpen
)
$ErrorActionPreference = 'Stop'
$pkg = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $InstallDir 'logs'
New-Item -ItemType Directory -Force $InstallDir, $logDir | Out-Null
Start-Transcript -Path (Join-Path $logDir ("install-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))) | Out-Null
Write-Host 'GHOST - developed by Youssef El Qady.' -ForegroundColor DarkGray
function Step($m) { Write-Host ""; Write-Host "== $m" -ForegroundColor Cyan }
function Fail($m) { Write-Host "STOPPED: $m" -ForegroundColor Red; try { Stop-Transcript | Out-Null } catch {}; exit 1 }
try {
  Step '1/9 Checking this PC'
  if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Fail 'Run as administrator (right click the installer, Run as administrator).' }
  if (-not [Environment]::Is64BitOperatingSystem) { Fail 'GHOST needs 64-bit Windows 10 or newer.' }
  if ([Environment]::OSVersion.Version.Major -lt 10) { Fail 'GHOST needs Windows 10 or newer.' }
  $drive = (Get-Item $InstallDir).PSDrive
  if ($drive.Free -lt 5GB) { Fail ("Less than 5 GB free on drive {0}:" -f $drive.Name) }
  foreach ($f in 'api\GHOST.API.exe','frontend\node.exe','frontend\server.js','migrations\ghost-migrate.exe','bootstrap\GHOST.Bootstrap.exe','seed\GHOST.Seed.exe','seed\venue-seed.json') {
    if (-not (Test-Path (Join-Path $pkg $f))) { Fail "The package is incomplete: $f is missing. Copy the whole GHOST folder again." }
  }
  # The desktop app is optional so an older package still installs (it then opens in the browser).
  $hasDesktop = Test-Path (Join-Path $pkg 'desktop\GHOST.exe')
  if (-not $hasDesktop) { Write-Host 'WARNING: desktop\GHOST.exe is not in this package. GHOST will open in Chrome or Edge instead of the desktop app.' -ForegroundColor Yellow }
  # Verify the package was not damaged in copying.
  $sums = Join-Path $pkg 'SHA256SUMS.txt'
  if (Test-Path $sums) {
    $bad = 0
    foreach ($line in Get-Content $sums) {
      if ($line -match '^([0-9a-f]{64})\s+\*?(.+)$') {
        $file = Join-Path $pkg ($Matches[2] -replace '^\./','')
        if (-not (Test-Path $file) -or (Get-FileHash $file -Algorithm SHA256).Hash.ToLower() -ne $Matches[1]) { $bad++ }
      }
    }
    if ($bad -gt 0) { Fail "$bad package file(s) are damaged or missing. Copy the GHOST folder again from the original drive." }
    Write-Host 'Package files verified.'
  } else { Write-Host 'WARNING: SHA256SUMS.txt not found, package integrity not verified.' -ForegroundColor Yellow }
  foreach ($port in 5153, 3000) {
    $c = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue
    if ($c) { $owner = (Get-Process -Id $c[0].OwningProcess -ErrorAction SilentlyContinue).ProcessName; if ($owner -notin 'GHOST.API','node') { Fail "Port $port is used by '$owner'. Close it first." } }
  }

  Step '2/9 SQL Server'
  $instances = @(Get-Service -Name 'MSSQLSERVER','MSSQL$*' -ErrorAction SilentlyContinue)
  if (-not $SqlInstance) {
    if ($instances.Count -eq 1) { $SqlInstance = if ($instances[0].Name -eq 'MSSQLSERVER') { 'MSSQLSERVER' } else { $instances[0].Name -replace '^MSSQL\$','' } }
    elseif ($instances.Count -gt 1) { Write-Host ($instances | ForEach-Object Name | Out-String); Fail 'More than one SQL Server found. Re-run with -SqlInstance <name>.' }
  }
  if (-not $SqlInstance) {
    $setup = Get-ChildItem (Join-Path $pkg 'prereq') -Filter 'SQLEXPR*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $setup) { Fail 'No SQL Server found and no SQLEXPR*.exe in the prereq folder. Put the SQL Server Express installer (downloaded from Microsoft) in the prereq folder and run again.' }
    Write-Host "Installing SQL Server Express from $($setup.Name). This takes 10-20 minutes..."
    $SqlInstance = 'GHOSTSQL'
    # Local only: no TCP, no named pipes (shared memory). Administrators and the GHOST service account get access.
    $args = @('/Q','/ACTION=Install','/IACCEPTSQLSERVERLICENSETERMS','/FEATURES=SQLEngine',"/INSTANCENAME=$SqlInstance",
      '/SQLSYSADMINACCOUNTS=BUILTIN\Administrators','NT AUTHORITY\SYSTEM','/TCPENABLED=0','/NPENABLED=0','/UPDATEENABLED=0','/SECURITYMODE=Windows')
    $p = Start-Process -FilePath $setup.FullName -ArgumentList $args -Wait -PassThru
    if ($p.ExitCode -notin 0, 3010) { Fail "SQL Server setup failed (code $($p.ExitCode)). See the Summary log under C:\Program Files\Microsoft SQL Server\*\Setup Bootstrap\Log." }
    $instances = @(Get-Service -Name "MSSQL`$$SqlInstance" -ErrorAction SilentlyContinue)
  }
  $sqlSvcName = if ($SqlInstance -eq 'MSSQLSERVER') { 'MSSQLSERVER' } else { "MSSQL`$$SqlInstance" }
  $sqlSvc = Get-Service -Name $sqlSvcName -ErrorAction SilentlyContinue
  if (-not $sqlSvc) { Fail "SQL Server service $sqlSvcName was not found." }
  if ($sqlSvc.Status -ne 'Running') { Start-Service $sqlSvcName; $sqlSvc.WaitForStatus('Running','00:02:00') }
  $server = if ($SqlInstance -eq 'MSSQLSERVER') { '(local)' } else { "(local)\$SqlInstance" }
  Write-Host "Using SQL Server: $server"

  function Invoke-Sql([string]$db, [string]$sql, [switch]$Scalar, [int]$TimeoutSeconds = 300) {
    $cn = New-Object System.Data.SqlClient.SqlConnection "Server=$server;Database=$db;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15"
    $cn.Open(); try { $cmd = $cn.CreateCommand(); $cmd.CommandText = $sql; $cmd.CommandTimeout = $TimeoutSeconds; if ($Scalar) { $cmd.ExecuteScalar() } else { [void]$cmd.ExecuteNonQuery() } } finally { $cn.Close() }
  }
  try { $edition = Invoke-Sql 'master' "SELECT CAST(SERVERPROPERTY('Edition') AS nvarchar(200))" -Scalar } catch { Fail "Cannot connect to $server as the current Windows user: $($_.Exception.Message)" }
  Write-Host "SQL Server edition: $edition"

  Step '3/9 Database'
  if ($DatabaseName -notmatch '^[A-Za-z0-9_]{1,40}$') { Fail 'Database name may contain only letters, digits and underscore.' }
  $exists = [int](Invoke-Sql 'master' "SELECT COUNT(*) FROM sys.databases WHERE name = N'$DatabaseName'" -Scalar) -gt 0
  $connStr = "Server=$server;Database=$DatabaseName;Integrated Security=True;TrustServerCertificate=True"
  # An upgrade is an existing GHOST install on this PC pointing at this database: replace the program, keep everything else.
  $isUpgrade = $exists -and (Test-Path (Join-Path (Join-Path $InstallDir 'app') 'api\GHOST.API.exe'))
  $freshInstall = $false
  if ($exists -and -not $UseExistingDatabase) {
    if ($isUpgrade) {
      Write-Host "Found an existing GHOST installation in $InstallDir using the database '$DatabaseName'."
      Write-Host 'UPGRADE: the program files are replaced. The database, its data, the users and the backups are NOT touched.'
      Write-Host 'No schema change and no starting data are applied by an upgrade.'
      $UseExistingDatabase = $true
    } else {
      Fail "Database '$DatabaseName' already exists and there is no GHOST installation in $InstallDir using it. The installer will NOT touch an existing database. If it is the right one and already prepared, run again with -UseExistingDatabase. Otherwise choose another -DatabaseName."
    }
  }
  if (-not $exists) {
    if ($UseExistingDatabase) { Fail "-UseExistingDatabase was given but '$DatabaseName' does not exist." }
    Write-Host "A NEW empty database named '$DatabaseName' will be created on $server."
    $answer = Read-Host "Type CREATE $DatabaseName to confirm"
    if ($answer -cne "CREATE $DatabaseName") { Fail 'Not confirmed. Nothing was changed.' }
    Invoke-Sql 'master' "CREATE DATABASE [$DatabaseName]"
    Write-Host 'Database created. Applying the GHOST schema...'
    & (Join-Path $pkg 'migrations\ghost-migrate.exe') --connection $connStr
    if ($LASTEXITCODE -ne 0) { Fail 'Schema setup failed. The new empty database was left in place for inspection (it holds no business data).' }
    $freshInstall = $true
  } else { Write-Host "Using the existing database '$DatabaseName' as is. No schema change is made. If /health/ready says migrations are pending, apply them yourself after your approval." }

  # Safety copy of the database BEFORE anything is stopped or replaced. If it cannot be made and verified, the installer stops and nothing has changed.
  # Written to the SQL Server default backup folder: the SQL Server service account is always allowed to write there.
  if ($exists -and -not $freshInstall) {
    Step '3b/9 Safety backup of the database (before any change)'
    try {
      $bakDir = [string](Invoke-Sql 'master' "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(500))" -Scalar)
      if ([string]::IsNullOrWhiteSpace($bakDir)) { Fail 'Could not find the SQL Server backup folder, so no safety backup was made. Nothing was changed.' }
      $bakFile = Join-Path $bakDir ("{0}_before-upgrade_{1}.bak" -f $DatabaseName, (Get-Date -Format 'yyyyMMdd-HHmmss'))
      Write-Host "Backing up '$DatabaseName' to $bakFile (this can take a few minutes)..."
      Invoke-Sql 'master' "BACKUP DATABASE [$DatabaseName] TO DISK = N'$($bakFile.Replace("'","''"))' WITH CHECKSUM, INIT, STATS = 10" -TimeoutSeconds 3600
      Invoke-Sql 'master' "RESTORE VERIFYONLY FROM DISK = N'$($bakFile.Replace("'","''"))' WITH CHECKSUM" -TimeoutSeconds 3600
      Write-Host "Safety backup made and verified: $bakFile" -ForegroundColor Green
    } catch {
      Fail "The safety backup of '$DatabaseName' FAILED, so the installer stopped before changing anything. Reason: $($_.Exception.Message)"
    }
  }

  Step '4/9 Copying program files'
  $app = Join-Path $InstallDir 'app'
  foreach ($s in 'GHOST API','GHOST Frontend') { if (Get-Service $s -ErrorAction SilentlyContinue) { Stop-Service $s -Force -ErrorAction SilentlyContinue } }
  Stop-ScheduledTask -TaskName 'GHOST Frontend' -ErrorAction SilentlyContinue
  Get-Process -Name node -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
  Get-Process -Name GHOST -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep 2
  if ($isUpgrade -and (Test-Path $app)) {
    $prev = Join-Path $InstallDir 'app-previous'
    try {
      if (Test-Path $prev) { Remove-Item $prev -Recurse -Force }
      Rename-Item $app $prev
      Write-Host "The previous version was kept in $prev (delete it once the upgrade is checked)."
    } catch {
      Write-Host "Could not keep the previous version ($($_.Exception.Message)). The program files are replaced in place." -ForegroundColor Yellow
    }
  }
  New-Item -ItemType Directory -Force $app | Out-Null
  $dirs = @('api','frontend','bootstrap','migrations','installer','seed')
  if ($hasDesktop) { $dirs += 'desktop' }
  foreach ($d in $dirs) {
    $dst = Join-Path $app $d
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    Copy-Item (Join-Path $pkg $d) $dst -Recurse
  }

  Step '5/9 Backup folders'
  New-Item -ItemType Directory -Force $DataBackupDir | Out-Null
  $sqlAccount = (Get-CimInstance Win32_Service -Filter "Name='$sqlSvcName'").StartName
  & icacls $DataBackupDir /grant "${sqlAccount}:(OI)(CI)M" /T | Out-Null
  Write-Host "Local backups: $DataBackupDir (SQL Server account '$sqlAccount' can write there)"

  Step '6/9 GHOST API service'
  $svc = 'GHOST API'
  $regPath = "HKLM:\SYSTEM\CurrentControlSet\Services\$svc"
  $jwtKey = $null
  if (Test-Path $regPath) {   # keep the same signing key on re-install so users stay logged in
    $old = (Get-ItemProperty $regPath -ErrorAction SilentlyContinue).Environment
    $line = $old | Where-Object { $_ -like 'Authentication__Jwt__SigningKey=*' } | Select-Object -First 1
    if ($line) { $jwtKey = $line.Substring($line.IndexOf('=') + 1) }
    Stop-Service $svc -Force -ErrorAction SilentlyContinue; & sc.exe delete $svc | Out-Null; Start-Sleep 3
  }
  if (-not $jwtKey) { $bytes = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); $jwtKey = [Convert]::ToBase64String($bytes) }
  New-Service -Name $svc -BinaryPathName "`"$app\api\GHOST.API.exe`"" -DisplayName 'GHOST API' -StartupType Automatic -Description 'GHOST venue management API (this PC only)' | Out-Null
  & sc.exe config $svc start= delayed-auto depend= $sqlSvcName | Out-Null
  & sc.exe failure $svc reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
  & sc.exe failureflag $svc 1 | Out-Null
  $envList = @('ASPNETCORE_ENVIRONMENT=Production','ASPNETCORE_URLS=http://localhost:5153',
    "ConnectionStrings__DefaultConnection=$connStr",
    'Authentication__Jwt__Issuer=ghost-local','Authentication__Jwt__Audience=ghost-local',"Authentication__Jwt__SigningKey=$jwtKey",'Authentication__Jwt__AccessTokenLifetimeMinutes=10',
    'Authentication__RefreshToken__AllowedOrigins__0=http://localhost:3000','Authentication__RefreshToken__AllowedOrigins__1=http://127.0.0.1:3000',
    "Logging__File__Directory=$logDir",
    'Backup__Enabled=true',"Backup__Directory=$DataBackupDir",'Backup__RetentionCount=7','Backup__DailyAt=03:00','Backup__BackupOnShiftClose=true')
  if ($ExternalBackupDir) { $envList += "Backup__ExternalDirectory=$ExternalBackupDir", "Backup__ExternalDriveMarker=$((Split-Path -Qualifier $ExternalBackupDir) + '\.ghost-backup-drive')" }
  if ($ExternalDriveId) { $envList += "Backup__ExternalDriveId=$ExternalDriveId" }
  Set-ItemProperty -Path $regPath -Name Environment -Value $envList -Type MultiString
  $jwtKey = $null; $envList = $null

  Step '7/9 Screen (frontend) startup task'
  $task = 'GHOST Frontend'
  $arg = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$app\installer\Start-GHOST-Frontend.ps1`" -AppDir `"$app`" -LogDir `"$logDir`""
  $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arg
  $trigger = New-ScheduledTaskTrigger -AtStartup
  $settings = New-ScheduledTaskSettingsSet -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
  Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Settings $settings -User 'SYSTEM' -RunLevel Highest -Force | Out-Null

  Step '8/9 Shortcuts'
  $wsh = New-Object -ComObject WScript.Shell
  $desktopDir = [Environment]::GetFolderPath('CommonDesktopDirectory')
  $startMenuDir = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'GHOST'
  New-Item -ItemType Directory -Force $startMenuDir | Out-Null
  if ($hasDesktop) {
    $exe = Join-Path $app 'desktop\GHOST.exe'
    $workdir = (Join-Path $app 'desktop')
    # Two icons on the Desktop: each opens its own screen, and both can be open at the same time.
    $roles = @(
      @{ File = 'GHOST Staff.lnk'; Arg = '--role=staff'; Icon = 'icon-staff.ico'; Text = 'GHOST - شاشة الموظف' },
      @{ File = 'GHOST Admin.lnk'; Arg = '--role=admin'; Icon = 'icon-admin.ico'; Text = 'GHOST - شاشة الإدارة' }
    )
    foreach ($r in $roles) {
      $ico = Join-Path $app ('desktop\build\' + $r.Icon)
      $lnk = $wsh.CreateShortcut((Join-Path $desktopDir $r.File))
      $lnk.TargetPath = $exe
      $lnk.Arguments = $r.Arg
      $lnk.WorkingDirectory = $workdir
      $lnk.Description = $r.Text
      if (Test-Path $ico) { $lnk.IconLocation = "$ico,0" } else { $lnk.IconLocation = "$exe,0" }
      $lnk.Save()
    }
    # One icon from an older install opened the picker; the picker now lives in the Start Menu only.
    Remove-Item (Join-Path $desktopDir 'GHOST.lnk') -ErrorAction SilentlyContinue
    $pick = $wsh.CreateShortcut((Join-Path $startMenuDir 'GHOST.lnk'))
    $pick.TargetPath = $exe
    $pick.Arguments = ''
    $pick.WorkingDirectory = $workdir
    $pick.Description = 'GHOST - اختيار الشاشة'
    $pick.IconLocation = "$exe,0"
    $pick.Save()
    if (-not $NoAutoOpen) {
      $startup = Join-Path ([Environment]::GetFolderPath('CommonStartup')) 'GHOST.lnk'
      $l2 = $wsh.CreateShortcut($startup); $l2.TargetPath = $exe; $l2.Arguments = ''; $l2.WorkingDirectory = $workdir; $l2.IconLocation = "$exe,0"
      $l2.Save()
    }
  } else {
    $browser = @("$env:ProgramFiles (x86)\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Google\Chrome\Application\chrome.exe","${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $browser) { Write-Host 'WARNING: Edge or Chrome was not found. GHOST needs Chrome or Edge.' -ForegroundColor Yellow }
    $target = 'powershell.exe'
    $arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$app\installer\Open-GHOST.ps1`""
    $lnk = $wsh.CreateShortcut((Join-Path $desktopDir 'GHOST.lnk'))
    $lnk.TargetPath = $target; $lnk.Arguments = $arguments; $lnk.WorkingDirectory = $app; $lnk.Description = 'Open GHOST'
    $lnk.Save()
    if (-not $NoAutoOpen) {
      $startup = Join-Path ([Environment]::GetFolderPath('CommonStartup')) 'GHOST.lnk'
      $l2 = $wsh.CreateShortcut($startup); $l2.TargetPath = $target; $l2.Arguments = $arguments; $l2.WorkingDirectory = $app
      $l2.Save()
    }
  }

  Step '9/9 Starting and checking'
  Start-Service $svc
  Start-ScheduledTask -TaskName $task
  $ready = $false
  for ($i = 0; $i -lt 40; $i++) {
    try { $r = Invoke-RestMethod -Uri 'http://localhost:5153/health/ready' -TimeoutSec 5; if ($r.status -eq 'Ready') { $ready = $true; break } } catch { }
    Start-Sleep 3
  }
  if ($ready) {
    Write-Host 'API is READY (database reachable, schema up to date).' -ForegroundColor Green
    if ($isUpgrade) { Write-Host 'Upgrade finished. The database, its data, the users and the backups were not changed.' -ForegroundColor Green }
  } else {
    Write-Host 'API is NOT ready. Run Check-GHOST.ps1 and read the log in C:\GHOST\logs.' -ForegroundColor Yellow
    if ($isUpgrade) {
      Write-Host 'An upgrade never applies schema changes by itself. Open http://localhost:5153/health/ready: if it reports pending migrations, they stay unapplied until the owner approves applying them.' -ForegroundColor Yellow
    }
  }

  if ($ready -and $freshInstall) {
    $hasAdmin = $false
    Write-Host ''
    $a = Read-Host 'Create the first Admin account now? (y/N)'
    if ($a -match '^(y|yes)$') {
      $env:GHOST_CONNECTION_STRING = $connStr
      & (Join-Path $app 'bootstrap\GHOST.Bootstrap.exe')
      if ($LASTEXITCODE -eq 0) { $hasAdmin = $true }
      Remove-Item Env:\GHOST_CONNECTION_STRING -ErrorAction SilentlyContinue
    }
    # Starting data: devices and rates, menu, ingredients, recipes. Read from seed\venue-seed.json (ships with the venue's menu).
    $seedFile = Join-Path $app 'seed\venue-seed.json'
    $seedExe = Join-Path $app 'seed\GHOST.Seed.exe'
    if (-not (Test-Path $seedExe) -or -not (Test-Path $seedFile)) {
      Write-Host 'The starting-data tool is not in this package. Nothing was loaded.' -ForegroundColor Yellow
    } elseif (-not $hasAdmin) {
      Write-Host 'Starting data was NOT loaded: it needs an Admin account first. When the Admin exists, run:' -ForegroundColor Yellow
      Write-Host "  `"$seedExe`" `"$seedFile`" --apply --confirm-database $DatabaseName"
    } else {
      Write-Host ''
      Write-Host 'Starting data (devices and prices, menu, ingredients, recipes) comes from seed\venue-seed.json.'
      # Default is YES: the shipped file is the venue's reviewed menu, so a plain Enter loads it.
      $s = Read-Host 'Load the starting data now? (Y/n)'
      if ($s -notmatch '^(n|no)$') {
        $env:GHOST_CONNECTION_STRING = $connStr
        & $seedExe $seedFile --apply --confirm-database $DatabaseName
        $seedCode = $LASTEXITCODE
        Remove-Item Env:\GHOST_CONNECTION_STRING -ErrorAction SilentlyContinue
        if ($seedCode -eq 0) { Write-Host 'Starting data loaded.' -ForegroundColor Green }
        else {
          Write-Host "Starting data was NOT loaded (code $seedCode : 1 failed, 2 unsafe, 3 invalid file, 4 not ready). The program itself is installed and works." -ForegroundColor Yellow
          Write-Host "Fix seed\venue-seed.json, then run: `"$seedExe`" `"$seedFile`" --apply --confirm-database $DatabaseName"
        }
      } else { Write-Host 'Starting data skipped. The app opens empty until you load it.' }
    }
  }
  Write-Host ''
  $how = if ($hasDesktop) { 'the GHOST app' } else { 'Chrome or Edge' }
  Write-Host "Done. Use the GHOST icon on the Desktop ($how). Logs: C:\GHOST\logs. Backups: $DataBackupDir" -ForegroundColor Green
} catch { Write-Host ("STOPPED: " + $_.Exception.Message) -ForegroundColor Red; try { Stop-Transcript | Out-Null } catch {}; exit 1 }
try { Stop-Transcript | Out-Null } catch {}

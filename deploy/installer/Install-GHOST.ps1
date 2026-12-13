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
  [switch]$AllowNonProductionEdition,   # reuse an instance running Developer or Evaluation, for a documented test machine only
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

# The closing line has to match what actually happened. An upgrade that ends with the schema behind used to finish with
# "Done", which reads as a working till, while the screen task had already given up and the tills were closed
# (reviewer #1, round 15).
function Get-InstallOutcome([bool]$Ready, $LastReady, [bool]$IsUpgrade) {
  if ($Ready) { return [pscustomobject]@{ Finished = $true; Reason = $null } }
  $reason = 'the API did not become ready'
  if ($LastReady -and $LastReady.migrationsApplied -eq $false) { $reason = 'the database schema is behind this version' }
  elseif ($LastReady -and $LastReady.databaseReachable -eq $false) { $reason = 'the API cannot open the database' }
  return [pscustomobject]@{ Finished = $false; Reason = $reason }
}

# An upgrade stops the API, so an open shift loses the till mid-shift with no warning. The decision is kept separate from
# the prompt so it can be tested without a database (scripts\release\tests\Test-InstallerUpgrade.ps1): the phrase has to
# match exactly, because this is the one place where the installer stops a shop that is in the middle of trading
# (reviewer #1, round 15).
function Get-OpenShiftDecision([int]$OpenShifts, [string]$Answer, [switch]$CheckFailed) {
  # A check that could not run is not the same answer as "no shift is open". The count used to fall back to 0 on any SQL
  # error, so a locked or unreachable database let the upgrade stop the till mid-shift without asking (reviewer, round 17).
  if ($CheckFailed) {
    if ($Answer -ceq 'UPGRADE WITH OPEN SHIFT') { return [pscustomobject]@{ Proceed = $true; Message = 'Continuing although the open-shift check could not run, as confirmed.' } }
    return [pscustomobject]@{ Proceed = $false; Message = 'Stopped: the installer could not read the shift table, so it cannot tell whether a shift is open. Nothing was changed. Check that SQL Server is running and reachable, then run the installer again.' }
  }
  if ($OpenShifts -le 0) { return [pscustomobject]@{ Proceed = $true; Message = $null } }
  if ($Answer -ceq 'UPGRADE WITH OPEN SHIFT') { return [pscustomobject]@{ Proceed = $true; Message = 'Continuing with the shift open, as confirmed.' } }
  return [pscustomobject]@{ Proceed = $false; Message = 'Stopped: the shift is still open and nothing was changed. Close the shift in GHOST, then run the installer again.' }
}

# Deletes a folder tree, including names that contain square brackets. Remove-Item -Recurse is not used here because
# Windows PowerShell 5.1 re-reads every child path as a wildcard while it deletes, and the screen build has folders like
# .next\server\app\admin\debts\[recordId]. The .NET call takes the path literally and cannot half-fail on a bracket.
function Remove-GhostTree([string]$Path) {
  # Returns $true when the path is gone, $false when it could not be removed. Callers must look at the answer: a folder
  # that survives the delete makes Copy-Item copy the new tree INSIDE the old one, and the services then start old files.
  # Read-only files (the desktop build ships some, and Windows keeps the attribute on copy) make [IO.Directory]::Delete
  # throw, so the attributes are cleared first, with -LiteralPath so a bracketed name cannot hide a file from the sweep.
  if (-not (Test-Path -LiteralPath $Path)) { return $true }
  try {
    if ([IO.Directory]::Exists($Path)) {
      Get-ChildItem -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
        try { $_.Attributes = [IO.FileAttributes]::Normal } catch { }
      }
      [IO.Directory]::Delete($Path, $true)
    } elseif ([IO.File]::Exists($Path)) {
      [IO.File]::SetAttributes($Path, [IO.FileAttributes]::Normal)
      [IO.File]::Delete($Path)
    }
    if (Test-Path -LiteralPath $Path) { Write-Warning "Could not delete $Path : it is still there."; return $false }
    return $true
  } catch {
    Write-Warning "Could not delete $Path : $($_.Exception.Message)"
    return $false
  }
}

# Which build this package is, and whether it is the build that landed. Two failures cost a night of trading and both
# looked like success: a folder that survives the delete makes Copy-Item copy the new tree INSIDE the old one, and the
# services then start the previous files; and the installer printed "Done" either way (reviewer, round 19).
# Get-GhostBuildMarker reads the one file per program that changes with every build. installer\Install-GHOST.ps1 is in
# the list on purpose: if the copy did not land, this very script is still the old one, which is the cheapest proof the
# tree was replaced. Kept as functions so scripts\release\tests\Test-InstallerBuildMatch.ps1 can prove them without
# Windows, without SQL Server and without installing anything.
function Get-GhostBuildMarker([string]$Dir) {
  # Forward slashes on purpose: Join-Path and Test-Path read them on Windows too, and the test file
  # (scripts\release\tests\Test-InstallerBuildMatch.ps1) then runs unchanged on Linux, where a path with backslashes
  # would be one long file name and would quietly prove nothing.
  $markers = @('frontend/.next/BUILD_ID', 'api/GHOST.API.dll', 'desktop/GHOST.exe', 'installer/Install-GHOST.ps1')
  $found = @()
  foreach ($m in $markers) {
    $p = Join-Path $Dir $m
    if (Test-Path -LiteralPath $p) {
      $found += [pscustomobject]@{ Path = $m; Hash = (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLower() }
    }
  }
  return $found
}

# Returns one entry per marker that is missing from the installed tree or differs from the package. An empty result is
# the only thing that means "the copy replaced the tree". A package with no marker at all cannot be proven, so it is
# reported as a failure instead of passing quietly.
function Compare-GhostBuild([string]$PackageDir, [string]$InstallDir) {
  $bad = @()
  $marks = @(Get-GhostBuildMarker $PackageDir)
  if ($marks.Count -eq 0) {
    return @([pscustomobject]@{ Path = 'build-info'; Problem = 'the package has no file that identifies a build, so the copy cannot be proven' })
  }
  foreach ($m in $marks) {
    $installed = Join-Path $InstallDir $m.Path
    if (-not (Test-Path -LiteralPath $installed)) {
      $bad += [pscustomobject]@{ Path = $m.Path; Problem = 'is not in the installed folder' }
      continue
    }
    if ((Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash.ToLower() -ne $m.Hash) {
      $bad += [pscustomobject]@{ Path = $m.Path; Problem = 'is not the one in the package' }
    }
  }
  return $bad
}

# The commit the package was built from. scripts/release/build-release.sh writes build-info.json; a package assembled by
# hand has none, and then the folder name carries the same answer (GHOST-Release-<date>-<short sha>).
function Get-GhostBuildInfo([string]$PackageDir) {
  $file = Join-Path $PackageDir 'build-info.json'
  if (Test-Path -LiteralPath $file) {
    try {
      $j = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
      # ConvertFrom-Json turns the ISO timestamp into a DateTime, and [string] on that prints it in the machine's own
      # format, so the build time is put back into the shape the file used.
      $builtAt = ''
      if ($j.builtAt -is [datetime]) { $builtAt = $j.builtAt.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
      elseif ($j.builtAt) { $builtAt = [string]$j.builtAt }
      if ($j.commit) { return [pscustomobject]@{ Commit = [string]$j.commit; BuiltAt = $builtAt; Version = [string]$j.version; Prereq = @($j.prereq) } }
    } catch { }
  }
  $name = Split-Path -Leaf $PackageDir
  $short = ''
  if ($name -match '-([0-9a-fA-F]{7,40})$') { $short = $Matches[1] }
  return [pscustomobject]@{ Commit = $short; BuiltAt = ''; Version = $name; Prereq = @() }
}

# The license terms that have to be accepted before this installer runs Microsoft's SQL Server setup. The terms travel
# in the package beside the media and build-info.json lists them, so the owner on an offline PC can read what he is
# accepting instead of the installer passing /IACCEPTSQLSERVERLICENSETERMS behind his back (owner, 11 Dec 2026).
# Pure on purpose: the prompt in step 2/9 is the only part that talks to a person, which is what lets the decision be
# tested without Windows (scripts\release\tests\Test-InstallerAcceptance.ps1).
function Get-SqlAcceptanceDocument([string]$PackageDir, $Manifest) {
  $result = [pscustomobject]@{ Path = ''; Sha256 = ''; Bytes = 0; Product = ''; Listed = $false; Problem = '' }
  $prereqDir = Join-Path $PackageDir 'prereq'
  $listed = @()
  if ($Manifest -and $Manifest.Prereq) { $listed = @($Manifest.Prereq | Where-Object { $_ -and ([string]$_.file) -like '*.pdf' }) }
  $doc = $listed | Select-Object -First 1
  if (-not $doc) {
    # A package built before the terms travelled with it has no entry in the manifest. The document on disk is still
    # better than nothing, and it is what the person will read, so it is used and the fact that it was not listed is
    # kept in Listed = $false.
    $onDisk = @(Get-ChildItem -LiteralPath $prereqDir -Filter '*.pdf' -File -ErrorAction SilentlyContinue | Select-Object -First 1)
    if ($onDisk.Count -eq 0) {
      $result.Problem = 'The package carries no SQL Server license terms document (prereq\*.pdf), so the terms cannot be shown before SQL Server is installed. Nothing was changed.'
      return $result
    }
    $result.Path = $onDisk[0].FullName
    $result.Bytes = $onDisk[0].Length
    $result.Sha256 = (Get-FileHash -LiteralPath $onDisk[0].FullName -Algorithm SHA256).Hash.ToLower()
    return $result
  }
  $result.Listed = $true
  $result.Product = [string]$doc.product
  $path = Join-Path $prereqDir ([string]$doc.file)
  if (-not (Test-Path -LiteralPath $path)) {
    $result.Problem = "build-info.json lists $($doc.file) as a prerequisite, but that file is not in the package. Nothing was changed."
    return $result
  }
  $result.Path = $path
  $result.Bytes = (Get-Item -LiteralPath $path).Length
  $result.Sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLower()
  if ($doc.sha256 -and $result.Sha256 -ne ([string]$doc.sha256).ToLower()) {
    $result.Problem = "$($doc.file) is not the document this package was built with (sha256 $($result.Sha256), expected $($doc.sha256)). Nothing was changed."
  }
  return $result
}

# The answer that counts as accepting Microsoft's terms. Spelled out and case-sensitive on purpose: Enter, "y" and a
# stray keypress all mean "not accepted", so the install cannot go ahead on a reflex.
function Test-SqlAcceptanceAnswer([string]$Answer) {
  return ($Answer -ceq 'ACCEPT')
}

# What is actually on the PC, for the decision below: the edition and version of each instance, and whether it already
# holds the GHOST database. A connection that fails is reported as unreadable, never as safe.
function Get-SqlInstanceFacts([string]$Instance, [string]$ServiceStatus, [string]$DatabaseName) {
  $server = if ($Instance -eq 'MSSQLSERVER') { '(local)' } else { "(local)\$Instance" }
  $facts = [pscustomobject]@{ Instance = $Instance; Server = $server; ServiceStatus = $ServiceStatus; Edition = ''; EditionId = ''; Version = ''; HasGhostDatabase = $false; Reachable = $false; Problem = '' }
  try {
    $cn = New-Object System.Data.SqlClient.SqlConnection "Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10"
    $cn.Open()
    try {
      $cmd = $cn.CreateCommand(); $cmd.CommandTimeout = 20
      $cmd.CommandText = "SELECT CAST(SERVERPROPERTY('Edition') AS nvarchar(200)), CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(50)), (SELECT COUNT(*) FROM sys.databases WHERE name = N'$DatabaseName'), CAST(SERVERPROPERTY('EditionID') AS nvarchar(50))"
      $rdr = $cmd.ExecuteReader()
      if ($rdr.Read()) {
        $facts.Edition = [string]$rdr.GetValue(0)
        $facts.Version = [string]$rdr.GetValue(1)
        $facts.HasGhostDatabase = ([int]$rdr.GetValue(2) -gt 0)
        $facts.EditionId = [string]$rdr.GetValue(3)
        $facts.Reachable = $true
      }
      $rdr.Close()
    } finally { $cn.Close() }
  } catch { $facts.Problem = $_.Exception.Message }
  return $facts
}

# What an instance's edition allows. Keyed on SERVERPROPERTY('EditionID'), which is a stable number while the Edition
# string varies by bitness and licensing model ("Express Edition (64-bit)", "Enterprise Edition: Core-based Licensing").
# Production means Microsoft's terms allow running a venue on it; NonProduction means they do not; Unknown means this
# installer cannot vouch for it, and an edition it cannot classify is treated like one it cannot use.
function Get-SqlEditionInfo([string]$EditionId) {
  $map = @{
    '1804890536'  = @{ Class = 'Production';    Name = 'Enterprise' }
    '1872460670'  = @{ Class = 'Production';    Name = 'Enterprise Core-based' }
    '-1534726760' = @{ Class = 'Production';    Name = 'Standard' }
    '1293598313'  = @{ Class = 'Production';    Name = 'Web' }
    '-1592396055' = @{ Class = 'Production';    Name = 'Express' }
    '-133711905'  = @{ Class = 'Production';    Name = 'Express with Advanced Services' }
    '610778273'   = @{ Class = 'NonProduction'; Name = 'Enterprise Evaluation' }
    '-2117995310' = @{ Class = 'NonProduction'; Name = 'Developer' }
    '-1785266663' = @{ Class = 'NonProduction'; Name = 'Developer Standard' }
    '-1461570097' = @{ Class = 'NonProduction'; Name = 'Azure SQL Edge Developer' }
  }
  $id = ([string]$EditionId).Trim()
  if ($id -and $map.ContainsKey($id)) {
    $entry = $map[$id]
    $clause = ''
    if ($entry.Name -like '*Evaluation*') {
      # The 180 days is the part that takes a shop down rather than a lawyer's letter: the engine stops running.
      $clause = "Microsoft's terms say Evaluation may be used only to demonstrate and internally evaluate the software, may not be used in a production environment, and the engine stops running one hundred eighty (180) days after it is installed."
    } elseif ($entry.Name -like '*Developer*') {
      $clause = "Microsoft's terms say Developer may not be used in a production environment."
    }
    return [pscustomobject]@{ Class = $entry.Class; Name = $entry.Name; Id = $id; Clause = $clause }
  }
  return [pscustomobject]@{ Class = 'Unknown'; Name = 'Unrecognised'; Id = $id; Clause = "This installer does not recognise edition id '$id', so it cannot vouch for what Microsoft's terms allow on it." }
}

# The gate in front of both reuse paths: a venue cannot run on Developer or Evaluation, and an edition nobody here can
# classify is not evidence of a safe one. -AllowNonProductionEdition is a decision for one run on one machine and is
# never stored anywhere; the caller also makes the operator type the edition word, and records both in the transcript.
function Get-SqlEditionGate($Facts, [bool]$AllowNonProductionEdition) {
  $info = Get-SqlEditionInfo ([string]$Facts.EditionId)
  if ($info.Class -eq 'Production') {
    return [pscustomobject]@{ Allowed = $true; Acknowledge = $false; Info = $info; Reason = '' }
  }
  $shown = if ($Facts.Edition) { "$($info.Name) ($($Facts.Edition))" } else { $info.Name }
  $reason = "Instance '$($Facts.Instance)' runs $shown. $($info.Clause)"
  if (-not $AllowNonProductionEdition) {
    $reason = "$reason Nothing was changed. If this PC is deliberately a test machine, re-run with -AllowNonProductionEdition and type the edition word at the prompt; the switch, the word and this edition are recorded in the install log."
    return [pscustomobject]@{ Allowed = $false; Acknowledge = $false; Info = $info; Reason = $reason }
  }
  return [pscustomobject]@{ Allowed = $true; Acknowledge = $true; Info = $info; Reason = $reason }
}

# The typed answer that completes the override. The switch alone would let a script through with nobody looking, and the
# prompt alone would let someone press Enter; both are required, and the word is the edition's own name.
function Test-SqlEditionOverrideAnswer([string]$Answer, [string]$Word) {
  return ($Word -and $Answer -ceq $Word)
}

# The decision the contract's case matrix describes, as a pure function so it can be proven without a SQL Server
# (scripts\release\tests\Test-InstallerPreflightSql.ps1).
#   Install     - no SQL Server on the PC at all: install GHOSTSQL from the package
#   UseExisting - GHOSTSQL itself, or the one instance that already holds the GHOST database
#   Stop        - anything else, with the reason the caller prints
function Get-SqlInstanceDecision($Instances, [string]$RequestedInstance, [string]$InstalledInstance = 'GHOSTSQL', [string]$DatabaseName = 'GHOST', [switch]$AllowNonProductionEdition) {
  $list = @($Instances | Where-Object { $_ })
  $byName = @{}
  foreach ($i in $list) { $byName[[string]$i.Instance] = $i }
  $ours = $null
  if ($byName.ContainsKey($InstalledInstance)) { $ours = $byName[$InstalledInstance] }

  if ($RequestedInstance) {
    if ($RequestedInstance -eq $InstalledInstance) {
      if (-not $ours) {
        return [pscustomobject]@{ Action = 'Install'; Instance = $InstalledInstance; Reason = "No SQL Server on this PC, so GHOST installs its own instance ($InstalledInstance)." }
      }
    } elseif (-not $byName.ContainsKey($RequestedInstance)) {
      return [pscustomobject]@{ Action = 'Stop'; Instance = ''; Reason = "-SqlInstance '$RequestedInstance' is not installed on this PC. Nothing was changed." }
    } else {
      return [pscustomobject]@{ Action = 'Stop'; Instance = $RequestedInstance; Reason = "-SqlInstance '$RequestedInstance' names a SQL Server that GHOST did not install. Installing SQL Server 2025 beside it would replace shared files in that edition, so nothing was changed. See the reason below." }
    }
  }

  if ($ours) {
    if (-not $ours.Reachable) {
      return [pscustomobject]@{ Action = 'Stop'; Instance = $InstalledInstance; Reason = "The instance GHOST installs ($InstalledInstance) exists but cannot be read: $($ours.Problem). Nothing was changed." }
    }
    $gate = Get-SqlEditionGate -Facts $ours -AllowNonProductionEdition ([bool]$AllowNonProductionEdition)
    if (-not $gate.Allowed) { return [pscustomobject]@{ Action = 'Stop'; Instance = $InstalledInstance; Reason = $gate.Reason } }
    return [pscustomobject]@{ Action = 'UseExisting'; Instance = $InstalledInstance; Reason = "$InstalledInstance is the instance GHOST installs, so it is used and nothing new is installed."; AcknowledgeEdition = $gate.Acknowledge; EditionWord = $gate.Info.Name; EditionId = $gate.Info.Id; EditionReason = $gate.Reason }
  }

  if ($list.Count -eq 0) {
    return [pscustomobject]@{ Action = 'Install'; Instance = $InstalledInstance; Reason = "No SQL Server on this PC, so GHOST installs its own instance ($InstalledInstance)." }
  }

  $holdsGhost = @($list | Where-Object { $_.HasGhostDatabase })
  if ($holdsGhost.Count -eq 1 -and $holdsGhost[0].Reachable) {
    $gate = Get-SqlEditionGate -Facts $holdsGhost[0] -AllowNonProductionEdition ([bool]$AllowNonProductionEdition)
    if (-not $gate.Allowed) { return [pscustomobject]@{ Action = 'Stop'; Instance = $holdsGhost[0].Instance; Reason = $gate.Reason } }
    return [pscustomobject]@{ Action = 'UseExisting'; Instance = $holdsGhost[0].Instance; Reason = "The database '$DatabaseName' already exists on instance '$($holdsGhost[0].Instance)', so that instance is used and no second one is created."; AcknowledgeEdition = $gate.Acknowledge; EditionWord = $gate.Info.Name; EditionId = $gate.Info.Id; EditionReason = $gate.Reason }
  }
  if ($holdsGhost.Count -gt 1) {
    return [pscustomobject]@{ Action = 'Stop'; Instance = ''; Reason = "More than one SQL Server on this PC holds a database named '$DatabaseName', so it is not clear which one is GHOST's. Nothing was changed." }
  }
  $unreadable = @($list | Where-Object { -not $_.Reachable })
  if ($unreadable.Count -gt 0) {
    $names = ($unreadable | ForEach-Object { "$($_.Instance) ($($_.Problem))" }) -join '; '
    return [pscustomobject]@{ Action = 'Stop'; Instance = ''; Reason = "A SQL Server on this PC cannot be read: $names. Whether installing SQL Server 2025 beside it is safe cannot be shown, so nothing was changed." }
  }
  $names = ($list | ForEach-Object { $_.Instance }) -join ', '
  return [pscustomobject]@{ Action = 'Stop'; Instance = ''; Reason = "This PC already runs SQL Server ($names), and GHOST did not install it. Microsoft's terms for SQL Server 2025 say that installing it beside an earlier supported edition replaces shared files in that edition, that this cannot be switched off, and that installing it is consent to those changes in every copy of SQL Server on the machine. Nothing was changed. A reviewed plan is needed first: which instance, what gets replaced, what else on this PC depends on those files, and a verified backup of the other instance taken before anything runs." }
}

# Whether the restore rehearsal can run on the instance this install will use, and what to say when it cannot. The
# rehearsal creates and drops a scratch database, which needs CREATE DATABASE; on an instance GHOST installed itself the
# service account is sysadmin there and this is moot, but on an instance GHOST did not install it is only db_owner, so
# the rehearsal reports a permission error and nothing else does. Saying that at install time, with the exact statement
# that fixes it, is the difference between a message someone can act on and one they cannot (owner, 13 Dec 2026).
function Get-RehearsalPermissionMessage([bool]$OursInstance, [bool]$IsSysadmin, [bool]$HasCreateAnyDatabase, [string]$Instance) {
  if ($OursInstance) { return '' }
  if ($IsSysadmin -or $HasCreateAnyDatabase) { return '' }
  return ("The restore rehearsal will report a permission error on this PC, and nothing else will. The rehearsal creates and drops a scratch database, which needs CREATE DATABASE, and on instance '" + $Instance + "', which GHOST did not install, the GHOST service account is only db_owner. Sales, reports, backups and the screens are not affected. To make the rehearsal work, a server administrator runs this once on that instance, and it works from then on:`n  USE master;`n  GRANT CREATE ANY DATABASE TO [NT AUTHORITY\SYSTEM];`nGHOST does not grant it by itself, on purpose: the installer only changes permissions on the instance it creates.")
}

# Reads the two facts the message above depends on. A check that cannot run is reported as unknown, and the caller says
# so rather than pretending the rehearsal will work.
function Get-RehearsalRights([string]$Server, [string]$Account = 'NT AUTHORITY\SYSTEM') {
  $result = [pscustomobject]@{ Checked = $false; IsSysadmin = $false; HasCreateAnyDatabase = $false; Problem = '' }
  try {
    $cn = New-Object System.Data.SqlClient.SqlConnection "Server=$Server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10"
    $cn.Open()
    try {
      $cmd = $cn.CreateCommand(); $cmd.CommandTimeout = 20
      $cmd.CommandText = "SELECT CASE WHEN IS_SRVROLEMEMBER('sysadmin', N'$Account') = 1 THEN 1 ELSE 0 END, (SELECT COUNT(*) FROM sys.server_permissions p JOIN sys.server_principals s ON s.principal_id = p.grantee_principal_id WHERE s.name = N'$Account' AND p.permission_name = 'CREATE ANY DATABASE' AND p.state IN ('G','W'))"
      $rdr = $cmd.ExecuteReader()
      if ($rdr.Read()) {
        $result.IsSysadmin = ([int]$rdr.GetValue(0) -eq 1)
        $result.HasCreateAnyDatabase = ([int]$rdr.GetValue(1) -gt 0)
        $result.Checked = $true
      }
      $rdr.Close()
    } finally { $cn.Close() }
  } catch { $result.Problem = $_.Exception.Message }
  return $result
}

# Verifies the package against SHA256SUMS.txt. Paths come from the manifest, and some of them contain brackets (the Next.js
# route folders, for example admin\debts\[recordId]\page.js). Test-Path and Get-FileHash read brackets as a wildcard, so
# every one of those files was counted as damaged and the install stopped at step 1 saying the package must be copied
# again, which copying could never fix. -LiteralPath is the whole fix. Kept as a function so it can be tested against a
# tree that really does contain a bracketed folder (scripts\release\tests\Test-InstallerPackageCheck.ps1).
function Test-PackageFiles([string]$PackageDir) {
  $sums = Join-Path $PackageDir 'SHA256SUMS.txt'
  $result = [pscustomobject]@{ Present = $false; Checked = 0; Bad = 0; BadFiles = @() }
  if (-not (Test-Path -LiteralPath $sums)) { return $result }
  $result.Present = $true
  foreach ($line in Get-Content -LiteralPath $sums) {
    if ($line -match '^([0-9a-f]{64})\s+\*?(.+)$') {
      $rel = $Matches[2] -replace '^\./', ''
      $file = Join-Path $PackageDir $rel
      $result.Checked++
      if (-not (Test-Path -LiteralPath $file)) { $result.Bad++; $result.BadFiles += $rel; continue }
      if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLower() -ne $Matches[1]) { $result.Bad++; $result.BadFiles += $rel }
    }
  }
  return $result
}

# Which external backup entries an upgrade must forget. A new folder is a different drive until this run names one, and
# keeping the old drive id would tie the backups to the previous drive's marker (reviewer #1, round 16). Split out so it can
# be tested without Windows, where Split-Path -Qualifier on a drive path behaves differently.
function Get-ExternalBackupDrop([string]$ExternalBackupDir, [string]$ExternalDriveId) {
  if ($ExternalBackupDir -and -not $ExternalDriveId) { return @('Backup__ExternalDriveId') }
  return @()
}

# Registers a scheduled task and tries once more if the first attempt throws. A failed registration used to abort the whole
# install at step 7, after the API service had already been created, which left the machine half installed with no
# instructions; the caller now gets a plain result and prints what to do (reviewer #1, round 15).
function Register-GhostTaskSafe {
  param([string]$TaskName, [scriptblock]$Register)
  $last = $null
  for ($attempt = 1; $attempt -le 2; $attempt++) {
    try { & $Register; return [pscustomobject]@{ Ok = $true; Attempts = $attempt; Error = $null } }
    catch { $last = $_.Exception.Message; Start-Sleep -Seconds 2 }
  }
  return [pscustomobject]@{ Ok = $false; Attempts = 2; Error = $last }
}

# The watchdog trigger. RepetitionDuration is deliberately not set: on Windows 10 and 11 a repetition with no duration means
# "repeat with no end", while [TimeSpan]::MaxValue serialises to P99999999DT23H59M59S and the task scheduler refuses that
# with "The task XML contains a value which is incorrectly formatted or out of range" (reported to Microsoft for Windows
# Server 2016, which shares this scheduler with Windows 10). A large finite duration is used only on a build that insists
# on being given one.
function New-GhostWatchdogTrigger([datetime]$StartAt, [int]$EveryMinutes) {
  $interval = New-TimeSpan -Minutes $EveryMinutes
  try { return (New-ScheduledTaskTrigger -Once -At $StartAt -RepetitionInterval $interval) }
  catch { return (New-ScheduledTaskTrigger -Once -At $StartAt -RepetitionInterval $interval -RepetitionDuration (New-TimeSpan -Days 3650)) }
}

# Builds the service environment for the new install. The old entries are the starting point: anything the installer does
# not recalculate is kept, which is how the external backup settings, and anything a technician added by hand, survive an
# upgrade run that does not repeat the matching parameters. Kept as a function of its own so it can be tested without
# Windows (scripts\release\tests\Test-InstallerEnvironment.ps1).
function Merge-ServiceEnvironment {
  param(
    [string[]]$Old = @(),
    [hashtable]$Recomputed = @{},
    [System.Collections.IDictionary]$Fresh = @{},
    [hashtable]$Explicit = @{},
    [string[]]$Drop = @()
  )
  $map = [ordered]@{}
  foreach ($line in @($Old)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $i = $line.IndexOf('=')
    if ($i -lt 1) { continue }
    $key = $line.Substring(0, $i)
    if ($Recomputed.ContainsKey($key)) { continue }
    if (-not $map.Contains($key)) { $map[$key] = $line.Substring($i + 1) }
  }
  foreach ($key in @($Fresh.Keys)) { if (-not $map.Contains($key)) { $map[$key] = [string]$Fresh[$key] } }
  foreach ($key in @($Recomputed.Keys)) { $map[$key] = [string]$Recomputed[$key] }
  foreach ($key in @($Explicit.Keys)) { $map[$key] = [string]$Explicit[$key] }
  foreach ($key in @($Drop)) { if ($map.Contains($key)) { $map.Remove($key) } }
  $entries = @($map.Keys | ForEach-Object { "$_=$($map[$_])" })
  $carried = @()
  foreach ($line in @($Old)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $i = $line.IndexOf('=')
    if ($i -lt 1) { continue }
    $key = $line.Substring(0, $i)
    if (-not $Recomputed.ContainsKey($key) -and ($Drop -notcontains $key)) { $carried += $key }
  }
  return [pscustomobject]@{ Entries = $entries; Carried = $carried }
}

  $build = Get-GhostBuildInfo $pkg
  $buildLabel = if ($build.Commit) { $build.Commit } else { 'unknown' }
  Write-Host ("This package is build {0} ({1}){2}." -f $buildLabel, $build.Version, $(if ($build.BuiltAt) { ", built $($build.BuiltAt)" } else { '' })) -ForegroundColor DarkGray

  Step '1/9 Checking this PC'
  if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Fail 'Run as administrator (right click the installer, Run as administrator).' }
  if (-not [Environment]::Is64BitOperatingSystem) { Fail 'GHOST needs 64-bit Windows 10 or newer.' }
  if ([Environment]::OSVersion.Version.Major -lt 10) { Fail 'GHOST needs Windows 10 or newer.' }
  $drive = (Get-Item -LiteralPath $InstallDir).PSDrive
  if ($drive.Free -lt 5GB) { Fail ("Less than 5 GB free on drive {0}:" -f $drive.Name) }
  foreach ($f in 'api\GHOST.API.exe','frontend\node.exe','frontend\server.js','migrations\ghost-migrate.exe','bootstrap\GHOST.Bootstrap.exe','seed\GHOST.Seed.exe','seed\venue-seed.json') {
    if (-not (Test-Path -LiteralPath (Join-Path $pkg $f))) { Fail "The package is incomplete: $f is missing. Copy the whole GHOST folder again." }
  }
  # The desktop app is optional so an older package still installs (it then opens in the browser).
  $hasDesktop = Test-Path -LiteralPath (Join-Path $pkg 'desktop\GHOST.exe')
  if (-not $hasDesktop) { Write-Host 'WARNING: desktop\GHOST.exe is not in this package. GHOST will open in Chrome or Edge instead of the desktop app.' -ForegroundColor Yellow }
  # Verify the package was not damaged in copying.
  $pkgCheck = Test-PackageFiles -PackageDir $pkg
  if ($pkgCheck.Present) {
    if ($pkgCheck.Bad -gt 0) {
      foreach ($f in @($pkgCheck.BadFiles | Select-Object -First 5)) { Write-Host "  damaged or missing: $f" -ForegroundColor Red }
      Fail "$($pkgCheck.Bad) package file(s) are damaged or missing. Copy the GHOST folder again from the original drive."
    }
    Write-Host "Package files verified ($($pkgCheck.Checked) files)."
  } else { Write-Host 'WARNING: SHA256SUMS.txt not found, package integrity not verified.' -ForegroundColor Yellow }
  foreach ($port in 5153, 3000) {
    $c = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue
    if ($c) { $owner = (Get-Process -Id $c[0].OwningProcess -ErrorAction SilentlyContinue).ProcessName; if ($owner -notin 'GHOST.API','node') { Fail "Port $port is used by '$owner'. Close it first." } }
  }

  Step '2/9 SQL Server'
  # A PC that already runs SQL Server is not safe to install 2025 on: the terms say the installer replaces shared files
  # in the earlier edition, that this cannot be switched off, and that installing is consent across every copy on the
  # machine. So the answer comes from what is actually on the PC, is printed with its evidence, and the machine is left
  # alone unless the instance is ours (owner, 11 Dec 2026). A PC with no SQL Server sees none of this.
  $found = @()
  foreach ($svc in @(Get-Service -Name 'MSSQLSERVER','MSSQL$*' -ErrorAction SilentlyContinue)) {
    $name = if ($svc.Name -eq 'MSSQLSERVER') { 'MSSQLSERVER' } else { $svc.Name -replace '^MSSQL\$','' }
    $found += Get-SqlInstanceFacts -Instance $name -ServiceStatus ([string]$svc.Status) -DatabaseName $DatabaseName
  }
  $decision = Get-SqlInstanceDecision -Instances $found -RequestedInstance $SqlInstance -DatabaseName $DatabaseName -AllowNonProductionEdition:$AllowNonProductionEdition
  if ($found.Count -gt 0) {
    Write-Host 'SQL Server on this PC:' -ForegroundColor DarkGray
    foreach ($i in $found) {
      $state = if (-not $i.Reachable) { "not readable: $($i.Problem)" } elseif ($i.HasGhostDatabase) { "holds $DatabaseName" } else { 'no GHOST database' }
      Write-Host ("  {0,-14} {1,-44} {2,-12} {3,-10} {4}" -f $i.Instance, $i.Edition, $i.Version, $i.ServiceStatus, $state) -ForegroundColor DarkGray
    }
  }
  if ($decision.Action -eq 'Stop') { Fail $decision.Reason }
  Write-Host $decision.Reason -ForegroundColor DarkGray
  if ($decision.Action -eq 'UseExisting' -and $decision.Instance -ne 'GHOSTSQL') {
    # GHOST is being pointed at an instance it did not create, which is the laptop case: everything works except the
    # restore rehearsal, and the person installing deserves to know that before the shop opens, not from a red banner
    # in the backup screen a month later.
    $rehearsalServer = if ($decision.Instance -eq 'MSSQLSERVER') { '(local)' } else { "(local)\$($decision.Instance)" }
    $rights = Get-RehearsalRights -Server $rehearsalServer
    if (-not $rights.Checked) {
      Write-Host ("Could not check whether the restore rehearsal can run here ({0}). If it reports a permission error later, that is the reason." -f $rights.Problem) -ForegroundColor Yellow
    } else {
      $msg = Get-RehearsalPermissionMessage -OursInstance $false -IsSysadmin $rights.IsSysadmin -HasCreateAnyDatabase $rights.HasCreateAnyDatabase -Instance $decision.Instance
      if ($msg) { Write-Host ''; Write-Host $msg -ForegroundColor Yellow }
    }
  }
  if ($decision.AcknowledgeEdition) {
    # The switch alone would let a script through with nobody looking and the prompt alone would let someone press
    # Enter, so both are required, and the typed word is the edition's own name. Nothing is stored: it is a decision
    # for this run on this machine, and a saved flag would quietly become the default for the next person.
    Write-Host ''
    Write-Host $decision.EditionReason -ForegroundColor Yellow
    Write-Host 'Typing the edition word is the record that this PC is not the venue. It is written into the install log.' -ForegroundColor Yellow
    $word = Read-Host ("Type {0} to continue" -f $decision.EditionWord)
    if (-not (Test-SqlEditionOverrideAnswer $word $decision.EditionWord)) { Fail "The edition was not confirmed, so nothing was changed. This instance runs $($decision.EditionWord) (edition id $($decision.EditionId))." }
    Write-Host ("EDITION OVERRIDE: -AllowNonProductionEdition on instance '{0}', edition '{1}', edition id {2}, typed '{3}'. Clause overridden: {4} At {5}." -f $decision.Instance, $decision.EditionWord, $decision.EditionId, $word, $decision.EditionReason, (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) -ForegroundColor Yellow
  }
  $SqlInstance = $decision.Instance
  if ($decision.Action -eq 'Install') {
    $setup = Get-ChildItem -LiteralPath (Join-Path $pkg 'prereq') -Filter 'SQLEXPR*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $setup) { Fail 'No SQL Server found and no SQLEXPR*.exe in the prereq folder. Use the GHOST-Setup package, which carries the SQL Server Express installer, or put that file in the prereq folder and run again.' }
    # On this offline PC this screen is the only place the owner can read what he is accepting, so nothing is installed
    # until he says so. A missing or wrong document stops the install rather than being accepted silently.
    $terms = Get-SqlAcceptanceDocument -PackageDir $pkg -Manifest $build
    if ($terms.Problem) { Fail $terms.Problem }
    Write-Host ''
    Write-Host 'SQL Server 2025 Express is Microsoft software. Its license terms travel in this package:' -ForegroundColor Yellow
    Write-Host ("  {0}" -f $terms.Path) -ForegroundColor Yellow
    Write-Host ("  sha256 {0} ({1} bytes)" -f $terms.Sha256, $terms.Bytes) -ForegroundColor DarkGray
    $open = Read-Host 'Type O and press Enter to open the terms now, or press Enter to go on'
    if ($open -match '^(o|open)$') { try { Start-Process -FilePath $terms.Path } catch { Write-Host ("Could not open it here ({0}). Open that file from the package folder." -f $_.Exception.Message) -ForegroundColor Yellow } }
    Write-Host ''
    Write-Host 'Installing SQL Server means accepting those terms for it.' -ForegroundColor Yellow
    $accept = Read-Host 'Type ACCEPT and press Enter to accept them and install SQL Server, or press Enter alone to stop'
    if (-not (Test-SqlAcceptanceAnswer $accept)) { Fail 'The license terms were not accepted, so SQL Server was not installed and nothing was changed.' }
    Write-Host ("License terms accepted: {0}, sha256 {1}, at {2}." -f (Split-Path -Leaf $terms.Path), $terms.Sha256, (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) -ForegroundColor Green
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
  $isUpgrade = $exists -and (Test-Path -LiteralPath (Join-Path (Join-Path $InstallDir 'app') 'api\GHOST.API.exe'))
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
    # The bundle is built from the API, so it builds the API host first, and that host validates the connection string
    # and the four Authentication:Jwt settings at startup, so --connection alone is not enough (first real install,
    # round 18). Apply-Migrations.ps1 gives the bundle exactly those settings and is also the line printed for the owner
    # when migrations are pending, so both paths run the same code.
    & (Join-Path $pkg 'installer\Apply-Migrations.ps1') -MigratorPath (Join-Path $pkg 'migrations\ghost-migrate.exe') -Connection $connStr
    $migrateCode = $LASTEXITCODE
    if ($migrateCode -ne 0) { Fail 'Schema setup failed. The new empty database was left in place for inspection (it holds no business data).' }
    $freshInstall = $true
  } else { Write-Host "Using the existing database '$DatabaseName' as is. No schema change is made. If /health/ready says migrations are pending, apply them yourself after your approval." }

  # An open shift means someone is trading right now: stopping the API would take the till away mid-shift.
  if ($isUpgrade) {
    $openShifts = 0
    $shiftCheckFailed = $false
    $shiftCheckError = $null
    try { $openShifts = [int](Invoke-Sql $DatabaseName "SELECT COUNT(*) FROM Shifts WHERE Status = 1" -Scalar) }
    catch { $shiftCheckFailed = $true; $shiftCheckError = $_.Exception.Message }
    if ($shiftCheckFailed) {
      Write-Host ''
      Write-Host "The installer could not read the shift table in '$DatabaseName', so it cannot tell whether a shift is open." -ForegroundColor Yellow
      Write-Host 'An upgrade stops the API and the screen, so a running shift cannot be closed until the upgrade is finished.' -ForegroundColor Yellow
      Write-Host "Reason: $shiftCheckError" -ForegroundColor Yellow
    } elseif ($openShifts -gt 0) {
      Write-Host ''
      Write-Host "There is an open shift in '$DatabaseName'." -ForegroundColor Yellow
      Write-Host 'An upgrade stops the API and the screen, so that shift cannot be closed until the upgrade is finished.' -ForegroundColor Yellow
    }
    $answer = ''
    if ($openShifts -gt 0 -or $shiftCheckFailed) { $answer = Read-Host 'Type UPGRADE WITH OPEN SHIFT to go ahead anyway, or press Enter to stop' }
    $decision = Get-OpenShiftDecision -OpenShifts $openShifts -Answer $answer -CheckFailed:$shiftCheckFailed
    if (-not $decision.Proceed) { Fail $decision.Message }
    if ($decision.Message) { Write-Host $decision.Message -ForegroundColor Yellow }
  }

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

  if ($isUpgrade) {
    Write-Host ''
    Write-Host 'Before the program files are replaced, read this:' -ForegroundColor Yellow
    Write-Host 'If this package contains a database change, the tills stay closed after the upgrade until the schema is updated.' -ForegroundColor Yellow
    Write-Host 'Nothing applies a schema change by itself: the owner approves it, then it is applied by hand. Do the upgrade when' -ForegroundColor Yellow
    Write-Host 'the shop is closed. The database was backed up in the step just before this one, so there is a way back.' -ForegroundColor Yellow
  }

  Step '4/9 Copying program files'
  $app = Join-Path $InstallDir 'app'
  $prev = Join-Path $InstallDir 'app-previous'
  foreach ($s in 'GHOST API','GHOST Frontend') { if (Get-Service $s -ErrorAction SilentlyContinue) { Stop-Service $s -Force -ErrorAction SilentlyContinue } }
  Stop-ScheduledTask -TaskName 'GHOST Frontend' -ErrorAction SilentlyContinue
  Get-Process -Name node -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
  Get-Process -Name GHOST -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
  Start-Sleep 2
  if ($isUpgrade -and (Test-Path -LiteralPath $app)) {
    try {
      if (-not (Remove-GhostTree $prev)) { throw "the old folder $prev could not be removed, so this version could not be kept aside" }
      Rename-Item -LiteralPath $app -NewName 'app-previous'
      Write-Host "The previous version was kept in $prev (delete it once the upgrade is checked)."
    } catch {
      Write-Host "Could not keep the previous version ($($_.Exception.Message)). The program files are replaced in place." -ForegroundColor Yellow
    }
  }
  # A copy that dies halfway leaves the services stopped and the program folder half-written. The database is untouched, so
  # the way back is to put the previous folder back; the instructions are printed here instead of a bare error, because
  # whoever is standing at the counter needs them then (reviewer #1, round 14).
  try {
    New-Item -ItemType Directory -Force $app | Out-Null
    $dirs = @('api','frontend','bootstrap','migrations','installer','seed')
    if ($hasDesktop) { $dirs += 'desktop' }
    foreach ($d in $dirs) {
      $dst = Join-Path $app $d
      if (-not (Remove-GhostTree $dst)) { throw "the old '$d' folder could not be removed from $app, so the new one was not copied over it" }
      Copy-Item -LiteralPath (Join-Path $pkg $d) -Destination $dst -Recurse
    }
    # The copy is checked against the package before anything is started. A tree that kept the old files answers "Done"
    # in the old installer and then serves the previous build, so the check throws into the block below, which stops the
    # run, names the files and prints the way back (reviewer, round 19).
    $notLanded = @(Compare-GhostBuild -PackageDir $pkg -InstallDir $app)
    if ($notLanded.Count -gt 0) {
      throw ("the program files were not fully replaced, so GHOST would keep running the previous build: " + (($notLanded | ForEach-Object { "$($_.Path) $($_.Problem)" }) -join '; '))
    }
    Write-Host ("Program files replaced. Installed build: {0} ({1})." -f $buildLabel, $build.Version) -ForegroundColor Green
  } catch {
    Write-Host ''
    Write-Host 'STOPPED: the program files could not be copied. The services are stopped and the program folder is only' -ForegroundColor Red
    Write-Host 'part written. The database and its data were not touched.' -ForegroundColor Red
    Write-Host "Reason: $($_.Exception.Message)" -ForegroundColor Red
    if ($isUpgrade -and (Test-Path -LiteralPath $prev)) {
      Write-Host ''
      Write-Host 'To put the previous version back, run these lines one at a time in a PowerShell window opened as' -ForegroundColor Yellow
      Write-Host 'administrator, then fix whatever stopped the copy and run the installer again:' -ForegroundColor Yellow
      Write-Host "  Get-Service 'GHOST API' -ErrorAction SilentlyContinue | Stop-Service -Force" -ForegroundColor Yellow
      Write-Host "  [IO.Directory]::Delete('$app', `$true)" -ForegroundColor Yellow
      Write-Host "  Rename-Item -LiteralPath '$prev' -NewName 'app'" -ForegroundColor Yellow
      Write-Host "  Start-Service 'GHOST API'" -ForegroundColor Yellow
      Write-Host "  Start-ScheduledTask -TaskName 'GHOST Frontend'" -ForegroundColor Yellow
      Write-Host "The previous version is in $prev and is still whole." -ForegroundColor Yellow
    } else {
      Write-Host ''
      Write-Host "There is no previous version to go back to. Delete '$app' and run the installer again." -ForegroundColor Yellow
    }
    try { Stop-Transcript | Out-Null } catch { }
    exit 1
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
  $oldEnv = @()
  if (Test-Path $regPath) {   # keep the same signing key on re-install so users stay logged in
    $oldEnv = @((Get-ItemProperty $regPath -ErrorAction SilentlyContinue).Environment | Where-Object { $_ })
    $line = $oldEnv | Where-Object { $_ -like 'Authentication__Jwt__SigningKey=*' } | Select-Object -First 1
    if ($line) { $jwtKey = $line.Substring($line.IndexOf('=') + 1) }
    Stop-Service $svc -Force -ErrorAction SilentlyContinue; & sc.exe delete $svc | Out-Null; Start-Sleep 3
  }
  if (-not $jwtKey) { $bytes = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); $jwtKey = [Convert]::ToBase64String($bytes) }
  New-Service -Name $svc -BinaryPathName "`"$app\api\GHOST.API.exe`"" -DisplayName 'GHOST API' -StartupType Automatic -Description 'GHOST venue management API (this PC only)' | Out-Null
  & sc.exe config $svc start= delayed-auto depend= $sqlSvcName | Out-Null
  & sc.exe failure $svc reset= 3600 actions= restart/5000/restart/15000/restart/60000 | Out-Null
  & sc.exe failureflag $svc 1 | Out-Null
  # The identity, connection string, URLs and log folder are always recalculated. The backup settings and any entry a
  # technician added by hand are kept from the previous install unless this run sets them: a re-install without
  # -ExternalBackupDir used to drop Backup__External* and silently stop the external backup (reviewer #1, round 14).
  $recomputed = @{
    'ASPNETCORE_ENVIRONMENT' = 'Production'
    'ASPNETCORE_URLS' = 'http://localhost:5153'
    'ConnectionStrings__DefaultConnection' = $connStr
    'Authentication__Jwt__Issuer' = 'ghost-local'
    'Authentication__Jwt__Audience' = 'ghost-local'
    'Authentication__Jwt__SigningKey' = $jwtKey
    'Authentication__Jwt__AccessTokenLifetimeMinutes' = '10'
    'Authentication__RefreshToken__AllowedOrigins__0' = 'http://localhost:3000'
    'Authentication__RefreshToken__AllowedOrigins__1' = 'http://127.0.0.1:3000'
    'Logging__File__Directory' = $logDir
  }
  $fresh = [ordered]@{
    'Backup__Enabled' = 'true'
    'Backup__Directory' = $DataBackupDir
    'Backup__RetentionCount' = '7'
    'Backup__DailyAt' = '03:00'
    'Backup__BackupOnShiftClose' = 'true'
  }
  $explicit = @{}
  $drop = @(Get-ExternalBackupDrop -ExternalBackupDir $ExternalBackupDir -ExternalDriveId $ExternalDriveId)
  if ($PSBoundParameters.ContainsKey('DataBackupDir')) { $explicit['Backup__Directory'] = $DataBackupDir }
  if ($ExternalBackupDir) {
    $explicit['Backup__ExternalDirectory'] = $ExternalBackupDir
    $explicit['Backup__ExternalDriveMarker'] = (Split-Path -Qualifier $ExternalBackupDir) + '\.ghost-backup-drive'
  }
  if ($ExternalDriveId) { $explicit['Backup__ExternalDriveId'] = $ExternalDriveId }
  $mergedEnv = Merge-ServiceEnvironment -Old $oldEnv -Recomputed $recomputed -Fresh $fresh -Explicit $explicit -Drop $drop
  $envList = $mergedEnv.Entries
  if ($mergedEnv.Carried.Count -gt 0) { Write-Host ("Kept from the previous install: " + (($mergedEnv.Carried | Sort-Object) -join ', ')) }
  if ($oldEnv -and -not $ExternalBackupDir -and ($oldEnv -like 'Backup__ExternalDirectory=*')) {
    Write-Host 'The external backup folder from the previous install was kept. Pass -ExternalBackupDir to change it.' -ForegroundColor Yellow
  }
  Set-ItemProperty -Path $regPath -Name Environment -Value $envList -Type MultiString
  $jwtKey = $null; $envList = $null; $recomputed = $null; $explicit = $null

  # The API service runs as LocalSystem and connects with Integrated Security, so that Windows identity needs a login on
  # this instance and rights in the database. Without it the service starts and every request fails on a login error, which
  # looks like "the program is broken" on the counter (reviewer #2, 4 Dec 2026). Grant it here and stop loudly if we cannot.
  $svcAccount = 'NT AUTHORITY\SYSTEM'
  try {
    $mcn = New-Object System.Data.SqlClient.SqlConnection "Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15"
    $mcn.Open(); $cmd = $mcn.CreateCommand()
    $cmd.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'$svcAccount') CREATE LOGIN [$svcAccount] FROM WINDOWS;"
    $cmd.ExecuteNonQuery() | Out-Null; $mcn.Close()
    $dcn = New-Object System.Data.SqlClient.SqlConnection "Server=$server;Database=$DatabaseName;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15"
    $dcn.Open(); $cmd = $dcn.CreateCommand()
    $cmd.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$svcAccount') CREATE USER [$svcAccount] FOR LOGIN [$svcAccount]; ALTER ROLE db_owner ADD MEMBER [$svcAccount];"
    $cmd.ExecuteNonQuery() | Out-Null; $dcn.Close()
    Write-Host "The service account '$svcAccount' can open database '$DatabaseName'."
  } catch {
    Write-Host '' 
    Write-Host "STOPPED: the API service account '$svcAccount' cannot be given access to '$DatabaseName'." -ForegroundColor Red
    Write-Host "Reason: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'The screen would open and every sale would fail. Run these once in SQL Server Management Studio as an administrator, then run this installer again:' -ForegroundColor Yellow
    Write-Host "  CREATE LOGIN [$svcAccount] FROM WINDOWS;" -ForegroundColor Yellow
    Write-Host "  -- then, inside database $DatabaseName :" -ForegroundColor Yellow
    Write-Host "  CREATE USER [$svcAccount] FOR LOGIN [$svcAccount]; ALTER ROLE db_owner ADD MEMBER [$svcAccount];" -ForegroundColor Yellow
    throw "Service account '$svcAccount' has no access to database '$DatabaseName'. Nothing was started."
  }

  Step '7/9 Screen (frontend) startup task'
  $task = 'GHOST Frontend'
  $arg = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$app\installer\Start-GHOST-Frontend.ps1`" -AppDir `"$app`" -LogDir `"$logDir`""
  $argCmd = $arg -replace '"', '\"'
  $screenTaskOk = $true
  $watchdogOk = $true
  $screenTaskError = $null
  $watchdogError = $null
  # The API service already exists at this point, so a task that cannot be registered must not stop the install: it prints
  # what to run and carries on, because a machine with a working API and a missing task can be repaired in one line, while
  # a machine that stopped at step 7 looks like a failed install with nothing to go on.
  try {
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arg
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $settings = New-ScheduledTaskSettingsSet -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    $r = Register-GhostTaskSafe -TaskName $task -Register { Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Settings $settings -User 'SYSTEM' -RunLevel Highest -Force | Out-Null }
    $screenTaskOk = $r.Ok; $screenTaskError = $r.Error
  } catch { $screenTaskOk = $false; $screenTaskError = $_.Exception.Message }
  if (-not $screenTaskOk) {
    Write-Host ''
    Write-Host "WARNING: the screen task '$task' could not be created." -ForegroundColor Yellow
    Write-Host "Reason: $screenTaskError" -ForegroundColor Yellow
    Write-Host 'Without it the screen does not open by itself. Either fix the reason and run the installer again, or create' -ForegroundColor Yellow
    Write-Host 'the task with this line in a window opened as administrator:' -ForegroundColor Yellow
    Write-Host ("  schtasks /create /tn `"$task`" /tr `"powershell.exe $argCmd`" /sc onstart /ru SYSTEM /rl highest /f") -ForegroundColor Yellow
  }

  # Watchdog: every 2 minutes, if the API service stopped or stopped answering, start it again. The service's own failure
  # recovery only acts when the process dies; a hung process or a stopped service needs someone to notice (reviewer #2).
  $wdTask = 'GHOST API Watchdog'
  $wdArg = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$app\installer\Watch-GHOST-API.ps1`" -ServiceName `"$svc`" -LogDir `"$logDir`""
  $wdArgCmd = $wdArg -replace '"', '\"'
  try {
    $wdAction = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $wdArg
    $wdTrigger = New-GhostWatchdogTrigger -StartAt (Get-Date).AddMinutes(1) -EveryMinutes 2
    $wdSettings = New-ScheduledTaskSettingsSet -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
    $r2 = Register-GhostTaskSafe -TaskName $wdTask -Register { Register-ScheduledTask -TaskName $wdTask -Action $wdAction -Trigger $wdTrigger -Settings $wdSettings -User 'SYSTEM' -RunLevel Highest -Force | Out-Null }
    $watchdogOk = $r2.Ok; $watchdogError = $r2.Error
  } catch { $watchdogOk = $false; $watchdogError = $_.Exception.Message }
  if (-not $watchdogOk) {
    Write-Host ''
    Write-Host "WARNING: the watchdog task '$wdTask' could not be created." -ForegroundColor Yellow
    Write-Host "Reason: $watchdogError" -ForegroundColor Yellow
    Write-Host 'The API still restarts itself if its process dies, but a stopped or hung service will not be noticed.' -ForegroundColor Yellow
    Write-Host 'Create the task with this line in a window opened as administrator:' -ForegroundColor Yellow
    Write-Host ("  schtasks /create /tn `"$wdTask`" /tr `"powershell.exe $wdArgCmd`" /sc minute /mo 2 /ru SYSTEM /rl highest /f") -ForegroundColor Yellow
  }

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
      if (Test-Path -LiteralPath $ico) { $lnk.IconLocation = "$ico,0" } else { $lnk.IconLocation = "$exe,0" }
      $lnk.Save()
    }
    # One icon from an older install opened the picker; the picker now lives in the Start Menu only.
    Remove-Item -LiteralPath (Join-Path $desktopDir 'GHOST.lnk') -ErrorAction SilentlyContinue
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
    $browser = @("$env:ProgramFiles (x86)\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Google\Chrome\Application\chrome.exe","${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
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
  if ($screenTaskOk) { Start-ScheduledTask -TaskName $task }
  $ready = $false
  $lastReady = $null
  for ($i = 0; $i -lt 40; $i++) {
    # Get-ReadyState reads the 503 body too, so a schema that is behind is reported as such instead of "not ready".
    try { $lastReady = Get-ReadyState 'http://localhost:5153/health/ready'; if ($lastReady.status -eq 'Ready') { $ready = $true; break } } catch { }
    Start-Sleep 3
  }
  if ($ready) {
    Write-Host 'API is READY (database reachable, schema up to date).' -ForegroundColor Green
    if ($isUpgrade) { Write-Host 'Upgrade finished. The database, its data, the users and the backups were not changed.' -ForegroundColor Green }
  } else {
    Write-Host 'API is NOT ready. Run Check-GHOST.ps1 and read the log in C:\GHOST\logs.' -ForegroundColor Yellow
    $h = $lastReady
    if ($h) {
      if ($h.migrationsApplied -eq $false) {
        Write-Host 'The database is behind this version: the schema needs an update. The owner approves it, then runs it; nothing applies it by itself.' -ForegroundColor Yellow
      } elseif ($h.databaseReachable -eq $false) {
        Write-Host "The API cannot open the database. Check the SQL Server service, and that the service account '$svcAccount' has a login (the CREATE LOGIN lines above)." -ForegroundColor Red
      }
    }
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
    if (-not (Test-Path -LiteralPath $seedExe) -or -not (Test-Path -LiteralPath $seedFile)) {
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
  if (-not $screenTaskOk -or -not $watchdogOk) { Write-Host 'One or both scheduled tasks were not created: see the WARNING lines above.' -ForegroundColor Yellow }
  $outcome = Get-InstallOutcome -Ready $ready -LastReady $lastReady -IsUpgrade $isUpgrade
  if ($outcome.Finished) {
    Write-Host "Done. Use the GHOST icon on the Desktop ($how). Logs: $logDir. Backups: $DataBackupDir" -ForegroundColor Green
    Write-Host ("Installed build: {0} ({1})." -f $buildLabel, $build.Version) -ForegroundColor Green
  } else {
    Write-Host "NOT FINISHED: GHOST is installed, but the tills will not open, because $($outcome.Reason)." -ForegroundColor Red
    Write-Host ("Installed build: {0} ({1})." -f $buildLabel, $build.Version) -ForegroundColor Yellow
    if ($lastReady -and $lastReady.migrationsApplied -eq $false) {
      Write-Host 'Once the owner approves the database update, apply it and start everything again, one line at a time:' -ForegroundColor Yellow
      Write-Host "  & `"$app\installer\Apply-Migrations.ps1`" -MigratorPath `"$app\migrations\ghost-migrate.exe`" -Connection `"$connStr`"" -ForegroundColor Yellow
      Write-Host "  Start-Service 'GHOST API'" -ForegroundColor Yellow
      Write-Host "  Start-ScheduledTask -TaskName 'GHOST Frontend'" -ForegroundColor Yellow
    }
    Write-Host "Logs: $logDir. Backups: $DataBackupDir" -ForegroundColor Yellow
    try { Stop-Transcript | Out-Null } catch { }
    exit 1
  }
} catch { Write-Host ("STOPPED: " + $_.Exception.Message) -ForegroundColor Red; try { Stop-Transcript | Out-Null } catch {}; exit 1 }
try { Stop-Transcript | Out-Null } catch {}

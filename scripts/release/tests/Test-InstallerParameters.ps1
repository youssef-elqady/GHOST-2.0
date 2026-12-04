<# Checks every parameter name the deployment scripts pass to a Task Scheduler or Windows service cmdlet against the
   parameter list Microsoft documents for that cmdlet.

   This exists because of a real near miss: Install-GHOST.ps1 was changed to pass -AllowStartOnBatteries, which does not
   exist (-AllowStartIfOnBatteries is the real name). The cmdlet threw, the new fail-soft catch turned the throw into a
   warning, and neither scheduled task was ever created. A wrong parameter name is invisible in review and silent at run
   time once something catches the error, so it is checked here by name.

   The lists below are the published parameters of each cmdlet, taken from learn.microsoft.com on 4 December 2026:
     .../powershell/module/scheduledtasks/new-scheduledtasksettingsset
     .../powershell/module/scheduledtasks/new-scheduledtaskaction
     .../powershell/module/scheduledtasks/new-scheduledtasktrigger
     .../powershell/module/scheduledtasks/register-scheduledtask
     .../powershell/module/scheduledtasks/unregister-scheduledtask
     .../powershell/module/scheduledtasks/start-scheduledtask
     .../powershell/module/scheduledtasks/stop-scheduledtask
     .../powershell/module/microsoft.powershell.management/new-service
     .../powershell/module/microsoft.powershell.management/get-service
     .../powershell/module/microsoft.powershell.management/start-service
     .../powershell/module/microsoft.powershell.management/stop-service
     .../powershell/module/nettcpip/get-nettcpconnection

   Run on Windows (PowerShell 5.1 or 7):
     powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release\tests\Test-InstallerParameters.ps1
   Exit code 0 means every parameter name used is a real one. #>
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $PSCommandPath
$root = [IO.Path]::Combine($here, '..', '..', '..')

$common = @('ErrorAction', 'WarningAction', 'InformationAction', 'Verbose', 'Debug', 'ErrorVariable', 'WarningVariable',
  'InformationVariable', 'OutVariable', 'OutBuffer', 'PipelineVariable', 'ProgressAction', 'WhatIf', 'Confirm')

$documented = @{
  'New-ScheduledTaskSettingsSet' = @('AllowStartIfOnBatteries', 'AsJob', 'CimSession', 'Compatibility', 'DeleteExpiredTaskAfter',
    'Disable', 'DisallowDemandStart', 'DisallowHardTerminate', 'DisallowStartOnRemoteAppSession', 'DontStopIfGoingOnBatteries',
    'DontStopOnIdleEnd', 'ExecutionTimeLimit', 'Hidden', 'IdleDuration', 'IdleWaitTimeout', 'MaintenanceDeadline',
    'MaintenanceExclusive', 'MaintenancePeriod', 'MultipleInstances', 'NetworkId', 'NetworkName', 'Priority', 'RestartCount',
    'RestartInterval', 'RestartOnIdle', 'RunOnlyIfIdle', 'RunOnlyIfNetworkAvailable', 'StartWhenAvailable', 'ThrottleLimit', 'WakeToRun')
  'New-ScheduledTaskAction' = @('Argument', 'AsJob', 'CimSession', 'Execute', 'Id', 'ThrottleLimit', 'WorkingDirectory')
  'New-ScheduledTaskTrigger' = @('AsJob', 'At', 'AtLogOn', 'AtStartup', 'CimSession', 'Daily', 'DaysInterval', 'DaysOfWeek',
    'Once', 'RandomDelay', 'RepetitionDuration', 'RepetitionInterval', 'ThrottleLimit', 'User', 'Weekly', 'WeeksInterval')
  'Register-ScheduledTask' = @('Action', 'AsJob', 'CimSession', 'Description', 'Force', 'InputObject', 'Password', 'Principal',
    'RunLevel', 'Settings', 'TaskName', 'TaskPath', 'ThrottleLimit', 'Trigger', 'User', 'Xml')
  'Unregister-ScheduledTask' = @('AsJob', 'CimSession', 'Confirm', 'InputObject', 'PassThru', 'TaskName', 'TaskPath', 'ThrottleLimit', 'WhatIf')
  'Start-ScheduledTask' = @('AsJob', 'CimSession', 'InputObject', 'TaskName', 'TaskPath', 'ThrottleLimit')
  'Stop-ScheduledTask' = @('AsJob', 'CimSession', 'InputObject', 'TaskName', 'TaskPath', 'ThrottleLimit')
  'New-Service' = @('BinaryPathName', 'Confirm', 'Credential', 'DependsOn', 'Description', 'DisplayName', 'Name',
    'SecurityDescriptorSddl', 'StartupType', 'WhatIf')
  'Get-Service' = @('Name', 'DisplayName', 'InputObject', 'Include', 'Exclude', 'DependentServices', 'RequiredServices', 'ComputerName')
  'Start-Service' = @('Name', 'DisplayName', 'InputObject', 'Include', 'Exclude', 'PassThru', 'DependentServices', 'RequiredServices', 'NoWait')
  'Stop-Service' = @('Name', 'DisplayName', 'InputObject', 'Include', 'Exclude', 'PassThru', 'Force', 'NoWait', 'DependentServices', 'RequiredServices')
  'Get-NetTCPConnection' = @('AppliedSetting', 'AsJob', 'CimSession', 'CreationTime', 'LocalAddress', 'LocalPort', 'OffloadState',
    'OwningProcess', 'RemoteAddress', 'RemotePort', 'State', 'ThrottleLimit')
}

# Every parameter written at the top level of the command, so that (New-TimeSpan -Minutes 1) inside an argument is not
# mistaken for a parameter of the cmdlet itself.
function Get-TopLevelParameter([string]$Text) {
  $out = @()
  $depth = 0
  for ($i = 0; $i -lt $Text.Length; $i++) {
    $ch = $Text[$i]
    if ($ch -eq '(') { $depth++ }
    elseif ($ch -eq ')') { $depth-- }
    elseif ($ch -eq '-' -and $depth -eq 0 -and ($i + 1) -lt $Text.Length -and [char]::IsLetter($Text[$i + 1])) {
      $j = $i + 1
      while ($j -lt $Text.Length -and ([char]::IsLetterOrDigit($Text[$j]) -or $Text[$j] -eq '_')) { $j++ }
      $out += $Text.Substring($i + 1, $j - $i - 1)
      $i = $j - 1
    }
  }
  return $out
}

$bad = 0
$checked = 0
function Report([bool]$ok, [string]$text) {
  if ($ok) { Write-Host "OK    $text" -ForegroundColor Green }
  else { Write-Host "FAIL  $text" -ForegroundColor Red; $script:bad++ }
}

$files = @(Get-ChildItem -Path ([IO.Path]::Combine($root, 'deploy')) -Recurse -Filter '*.ps1' -ErrorAction SilentlyContinue)
if ($files.Count -eq 0) { Write-Host 'FAIL  no deploy scripts found to check' -ForegroundColor Red; exit 1 }

foreach ($file in $files) {
  $n = 0
  foreach ($line in (Get-Content -Path $file.FullName)) {
    $n++
    foreach ($cmdlet in $documented.Keys) {
      $at = $line.IndexOf($cmdlet)
      if ($at -lt 0) { continue }
      # A cmdlet name inside a quoted string is text we print to the technician, not a call: skip it.
      if ((([regex]::Matches($line.Substring(0, $at), '"')).Count % 2) -eq 1) { continue }
      $tail = $line.Substring($at + $cmdlet.Length)
      # Stop at the end of this command: anything after a pipe, a semicolon or a closing brace belongs to another command.
      foreach ($stop in '|', ';', '}') {
        $cut = $tail.IndexOf($stop)
        if ($cut -ge 0) { $tail = $tail.Substring(0, $cut) }
      }
      foreach ($param in (Get-TopLevelParameter -Text $tail)) {
        $script:checked++
        $known = ($documented[$cmdlet] -contains $param) -or ($common -contains $param)
        if (-not $known) {
          Report $false "$($file.Name):$n passes -$param to $cmdlet, which has no such parameter"
        }
      }
    }
  }
}

# The named incident, kept as its own case so the reason is obvious if it ever comes back.
$installer = Get-Content -Raw -Path ([IO.Path]::Combine($root, 'deploy', 'installer', 'Install-GHOST.ps1'))
Report (-not ($installer -match 'AllowStartOnBatteries')) 'the installer never passes -AllowStartOnBatteries, which does not exist'
Report ($installer -match 'AllowStartIfOnBatteries') 'the installer passes -AllowStartIfOnBatteries, the documented name'

Write-Host ''
Write-Host "checked $checked parameter name(s) across $($files.Count) deploy script(s)"
if ($bad -gt 0) { Write-Host "$bad problem(s) found" -ForegroundColor Red; exit 1 }
Write-Host 'Every parameter name used is a documented one.' -ForegroundColor Green
exit 0

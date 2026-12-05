<# Applies the database schema. Used by Install-GHOST.ps1 at step 3/9, and by the owner when the database is behind after
   he has approved an update.

   Why this file exists: ghost-migrate.exe is an EF migration bundle built with -s src/GHOST.API, so running it builds the
   API host before it applies anything, and the API validates its settings at startup (ValidateOnStart): the connection
   string and four Authentication:Jwt values. The bundle's --connection argument tells it where to apply migrations, but it
   never reaches the host's configuration, and a fresh PC has no appsettings.json beside the bundle. The first real
   install stopped at step 3/9 with "ConnectionStrings:DefaultConnection is required. Configure it explicitly for this
   environment." This script gives the bundle exactly the settings the API insists on, so the schema step cannot be
   blocked by a missing setting again, and both the installer and the owner run the same code.

   The JWT values here are throwaway on purpose: applying migrations never authenticates anybody, and Install-GHOST.ps1
   generates the real signing key at step 6/9 for the service. #>
param(
  [Parameter(Mandatory)][string]$MigratorPath,
  [Parameter(Mandatory)][string]$Connection
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $MigratorPath)) { Write-Host "The migration tool is not there: $MigratorPath" -ForegroundColor Red; exit 3 }

$bytes = New-Object byte[] 48
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$settings = @{
  'ConnectionStrings__DefaultConnection' = $Connection
  'Authentication__Jwt__Issuer' = 'ghost-local'
  'Authentication__Jwt__Audience' = 'ghost-local'
  'Authentication__Jwt__SigningKey' = [Convert]::ToBase64String($bytes)
  'Authentication__Jwt__AccessTokenLifetimeMinutes' = '10'
}
try {
  foreach ($k in $settings.Keys) { Set-Item -Path "Env:\$k" -Value $settings[$k] }
  & $MigratorPath --connection $Connection
  $code = $LASTEXITCODE
} finally {
  # The installer runs in this same process, so nothing may be left behind for the next step.
  foreach ($k in $settings.Keys) { Remove-Item -Path "Env:\$k" -ErrorAction SilentlyContinue }
}
exit $code

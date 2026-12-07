# Installs (or updates) UsageTracker for the current user from source, using the installer.
#   - builds bin\ and dist\UsageTracker-v<ver>-setup.exe (tools\package.ps1, needs Inno Setup 6)
#   - runs the setup silently: it closes a running recorder, copies to %LOCALAPPDATA%\Programs\UsageTracker,
#     registers it in Settings > Apps and starts it (the app registers auto start and the Start menu shortcut)
# Usage: .\tools\install.ps1 [-NoBuild]
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
& "$root\tools\package.ps1" -NoBuild:$NoBuild -RequireInstaller | Out-Host
$ver = (Get-Content "$root\VERSION" -Raw).Trim()
$setup = Join-Path $root "dist\UsageTracker-v$ver-setup.exe"
$p = Start-Process $setup -ArgumentList '/SILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "Setup failed (exit code $($p.ExitCode))" }
$exe = Join-Path $env:LOCALAPPDATA 'Programs\UsageTracker\UsageTracker.exe'
Write-Host "Installed and started: $exe (v$((Get-Item $exe).VersionInfo.ProductVersion))"

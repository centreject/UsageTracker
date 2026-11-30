# Installs (or updates) UsageTracker for the current user and starts it.
#   - copies bin\UsageTracker.exe(.config) to %LOCALAPPDATA%\Programs\UsageTracker
#   - asks a running recorder to close first (it saves its data on close)
#   - renames locked exe to .old if a UI window is open (cleaned up on startup)
#   - starts the installed exe; it registers itself for auto start on first run
# Usage: .\tools\install.ps1 [-NoBuild]
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
if (-not $NoBuild) { & "$root\build.ps1" | Out-Host }
$dest = Join-Path $env:LOCALAPPDATA 'Programs\UsageTracker'
New-Item -ItemType Directory -Force $dest | Out-Null

Add-Type -Namespace UTI -Name U -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern System.IntPtr FindWindow(string c, string t); [DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr h, uint m, System.IntPtr w, System.IntPtr l);'
# the real recorder's window title holds its data folder (v0.7.2+)
$title = 'UsageTracker.Recorder|' + (Join-Path $env:LOCALAPPDATA 'UsageTracker').ToLowerInvariant()
$h = [UTI.U]::FindWindow('UsageTracker.Recorder', $title)
if ($h -ne [IntPtr]::Zero) {
    [void][UTI.U]::PostMessage($h, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)   # WM_CLOSE: save and exit
    for ($i = 0; $i -lt 100 -and [UTI.U]::FindWindow('UsageTracker.Recorder', $title) -ne [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 100 }
    if ([UTI.U]::FindWindow('UsageTracker.Recorder', $title) -ne [IntPtr]::Zero) {
        throw 'Running recorder did not close within 10 seconds.'
    }
    Write-Host 'Closed the running recorder.'
}
$exe = Join-Path $dest 'UsageTracker.exe'
$old = $null
if (Test-Path $exe) {
    $old = "$exe.old"
    try { if (Test-Path $old) { Remove-Item $old -Force } }
    catch { $old = "$exe." + (Get-Date -Format 'yyyyMMddHHmmss') + '.old' }
    Move-Item $exe $old -Force
}
try {
    Copy-Item "$root\bin\UsageTracker.exe" $exe -Force
    Copy-Item "$root\bin\UsageTracker.exe.config" "$exe.config" -Force
}
catch {
    if ($old -and (Test-Path $old)) {
        try { if (Test-Path $exe) { Remove-Item $exe -Force }; Move-Item $old $exe -Force } catch { }
    }
    throw
}
if ($old -and (Test-Path $old)) { Remove-Item $old -Force -ErrorAction SilentlyContinue }
Start-Process $exe
Write-Host "Installed and started: $exe (v$((Get-Item $exe).VersionInfo.ProductVersion))"

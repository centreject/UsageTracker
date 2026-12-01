# Captures the stats window (1100x800, demo data copy, ui.ini removed) for month/day/year views in dark and light.
param([string]$Exe, [string]$Demo, [string]$Out)
. (Join-Path $PSScriptRoot '_capture.ps1')
$cases = @(@('month-dark', '--view=2 --select=chrome.exe --theme=dark'), @('month-light', '--view=2 --select=chrome.exe --theme=light'),
           @('day', '--view=0 --select=chrome.exe --theme=dark'), @('year', '--view=3 --select=kakaotalk.exe --theme=dark'))
foreach ($c in $cases) {
  $data = Join-Path $env:TEMP ('cs-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
  $p = $null
  try {
    Copy-Item $Demo $data -Recurse
    Remove-Item (Join-Path $data 'ui.ini') -ErrorAction SilentlyContinue
    $p = Start-Process $Exe -ArgumentList ("--ui `"--data=$data`" " + $c[1]) -PassThru
    $h = Wait-MainWindow -Proc $p
    if ($h -eq [IntPtr]::Zero) { throw "stats window did not open in time ($($c[0]))" }
    [void][UsageTrackerCapture]::MoveWindow($h, 0, 0, 1100, 800, $true)
    Start-Sleep 1.5
    Save-WindowPng -Handle $h -Width 1100 -Height 800 -Out "$Out-$($c[0]).png"
  } finally {
    if ($p -and -not $p.HasExited) { $p.Kill(); Start-Sleep -Milliseconds 300 }
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
  }
}

# Opens the day view, pages back -Back days with the prev button, and captures the window (timeline check).
param([string]$Exe, [string]$Demo, [string]$Out, [int]$Back = 4, [string]$Theme = 'dark')
. (Join-Path $PSScriptRoot '_capture.ps1')
$data = Join-Path $env:TEMP ('ds-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
$p = $null
try {
  Copy-Item $Demo $data -Recurse
  Remove-Item (Join-Path $data 'ui.ini') -ErrorAction SilentlyContinue
  $p = Start-Process $Exe -ArgumentList "--ui `"--data=$data`" --view=0 --theme=$Theme" -PassThru
  $h = Wait-MainWindow -Proc $p
  if ($h -eq [IntPtr]::Zero) { throw 'stats window did not open in time' }
  [void][UsageTrackerCapture]::MoveWindow($h, 0, 0, 1100, 800, $true)
  Start-Sleep 1
  $bp = [UsageTrackerCapture]::FindChildByText($h, [string][char]0x25C0)
  if ($bp -eq [IntPtr]::Zero) { throw 'prev button not found' }
  for ($k = 0; $k -lt $Back; $k++) { [void][UsageTrackerCapture]::SendMessage($bp, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Milliseconds 500 }
  Start-Sleep 1
  Save-WindowPng -Handle $h -Width 1100 -Height 800 -Out $Out
} finally {
  if ($p -and -not $p.HasExited) { $p.Kill(); Start-Sleep -Milliseconds 300 }
  Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}

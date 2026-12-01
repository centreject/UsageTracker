# Captures a top-level window (by title) to a PNG for visual checks.
# Usage: .\tools\snap.ps1 -Title '사용 시간 기록' -Out shot.png
param([string]$Title, [string]$Out)
. (Join-Path $PSScriptRoot '_capture.ps1')
$h = [UsageTrackerCapture]::FindWindow([NullString]::Value, $Title)
if ($h -eq [IntPtr]::Zero) { throw "window '$Title' not found" }
$r = New-Object UsageTrackerCapture+RECT; [void][UsageTrackerCapture]::GetWindowRect($h, [ref]$r)
Save-WindowPng -Handle $h -Width ($r.R - $r.L) -Height ($r.B - $r.T) -Out $Out
"saved $Out"

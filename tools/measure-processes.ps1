# Phase-0 measurement for the planned process monitor (not part of the app; read-only on the PC).
# Compiles tools\measure\ProcMeasure.cs with the .NET Framework compiler that ships with Windows and starts it hidden.
# Every 5 s it takes a process snapshot, every 60 s it computes per-process CPU and GPU (PDH "GPU Engine"),
# and every 10 minutes it writes summary-<start time>.txt: rows per day for each threshold, short-lived
# processes, GPU use, what ran while the PC was idle, and the cost of measuring.
# The summary lists process names of this PC: share it privately, do not push it to the public repo.
# Usage:  .\tools\measure-processes.ps1 [-Hours 10] [-Out <folder>]     (default folder: testdata-measure, ignored by git)
#         .\tools\measure-processes.ps1 -Stop                           (stop running measurements)
# (ASCII only: Windows PowerShell 5.1 reads BOM-less scripts as the ANSI code page.)
param([double]$Hours = 10, [string]$Out = (Join-Path $PSScriptRoot '..\testdata-measure'), [switch]$Stop)
$ErrorActionPreference = 'Stop'

if ($Stop) {
    $running = @(Get-Process -Name 'proc-measure' -ErrorAction SilentlyContinue)
    $running | Stop-Process
    "Stopped $($running.Count) measurement(s)."
    return
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw ".NET Framework 4.x compiler not found: $csc" }
$Out = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force $Out | Out-Null
$exe = Join-Path $Out 'proc-measure.exe'
& $csc /nologo /optimize+ /platform:x64 "/out:$exe" (Join-Path $PSScriptRoot 'measure\ProcMeasure.cs')
if ($LASTEXITCODE -ne 0) { throw "Compile failed (exit code $LASTEXITCODE)" }

$hoursArg = $Hours.ToString([Globalization.CultureInfo]::InvariantCulture)
$p = Start-Process $exe -ArgumentList $hoursArg, ('"' + $Out + '"') -WindowStyle Hidden -PassThru
"Started measurement (pid $($p.Id)) for up to $Hours h."
"Results: $Out\summary-<start time>.txt, updated every 10 minutes (the first one after 10 minutes)."
"Keep the PC in normal use; sleep is fine. Stop early with: .\tools\measure-processes.ps1 -Stop"

# Runs the built-in self test (fake clock/windows/input, real file writing and reading) and prints the report.
# Usage: .\tools\selftest.ps1 [-Seeds 5001-6000]     exit code = number of failures
#   -Seeds: only the random-usage test, over that range of seeds (about 45 s per 1000). Run it after changing Tracker or SessionWriter.
param([string]$Seeds = '')
$ErrorActionPreference = 'Stop'
$exe = Resolve-Path "$PSScriptRoot\..\bin\UsageTracker.exe"
$report = Join-Path $env:TEMP ("UsageTracker-selftest-" + $PID + ".txt")
Remove-Item $report -ErrorAction SilentlyContinue
$p = Start-Process $exe -ArgumentList "--selftest=`"$report`"$(if ($Seeds) { " --seeds=$Seeds" })" -PassThru -Wait
if (Test-Path $report) {
    Get-Content $report -Encoding UTF8
    Remove-Item $report -ErrorAction SilentlyContinue
} else {
    Write-Error "SelfTest report was not created (exit code $($p.ExitCode)). Rebuild without -NoTests."
}
exit $p.ExitCode

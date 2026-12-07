# Runs the built-in self test (fake clock/windows/input, real file writing and reading) and prints the report.
# Usage: .\tools\selftest.ps1     exit code = number of failures
$ErrorActionPreference = 'Stop'
$exe = Resolve-Path "$PSScriptRoot\..\bin\UsageTracker.exe"
$report = Join-Path $env:TEMP ("UsageTracker-selftest-" + $PID + ".txt")
Remove-Item $report -ErrorAction SilentlyContinue
$p = Start-Process $exe -ArgumentList "--selftest=`"$report`"" -PassThru -Wait
if (Test-Path $report) {
    Get-Content $report -Encoding UTF8
    Remove-Item $report -ErrorAction SilentlyContinue
} else {
    Write-Error "SelfTest report was not created (exit code $($p.ExitCode)). Rebuild without -NoTests."
}
exit $p.ExitCode

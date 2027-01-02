# Judges the recorder's own resource log (health.tsv) against the targets, per version:
#   memory <= 6MB in the hourly rows (working set, an upper bound of Task Manager "Memory"; sleep, logoff and
#   exit touch more pages for a moment, so those rows are only shown), CPU < 0.1% average,
#   disk writes <= 20/hour (60 with process recording: 37 measured, 55 in the first hour), no errors. Sleep/shutdown gaps are excluded: only intervals between two rows
#   of the same process with no suspend/stop in between are counted.
# The log is written all the time in normal use, so no dedicated measuring period is needed:
# after installing a version, just use the PC and run this later.
# Rows written while processes are recorded carry "+p" after the version and are judged as a group of their own.
# Usage: .\tools\health-report.ps1 [-Data <dir>] [-Since 'yyyy-MM-dd HH:mm'] [-Version 0.9.0]
param([string]$Data = (Join-Path $env:LOCALAPPDATA 'UsageTracker'), [string]$Since = '', [string]$Version = '')
$file = Join-Path $Data 'health.tsv'
if (-not (Test-Path $file)) { "No health.tsv yet."; return }
$seq = 0
$all = Import-Csv $file -Delimiter "`t" | ForEach-Object {
    [pscustomobject]@{ Seq = ($seq++); Time = [datetime]$_.time; Event = $_.event; Version = $_.version; Pid = [int]$_.pid
        Ws = [double]$_.wsMB; Commit = [double]$_.commitMB; Cpu = [double]$_.cpuSec; Writes = [double]$_.writeOps; Handles = [int]$_.handles } }
if ($Since) { $all = $all | Where-Object { $_.Time -ge [datetime]$Since } }
if ($Version) { $all = $all | Where-Object { $_.Version -eq $Version } }
$all = @($all | Sort-Object Time, Seq)
if ($all.Count -lt 2) { "Not enough rows yet ($($all.Count))."; return }
$err = Join-Path $Data 'error.log'
$errLines = @()
if (Test-Path $err) { $errLines = @(Get-Content $err -Encoding UTF8) }

function Report($rows, $label, $nextStart) {
    $awake = 0.0; $cpu = 0.0; $writes = 0.0
    $inSleep = ($rows[0].Event -eq 'suspend')
    for ($i = 1; $i -lt $rows.Count; $i++) {
        $a = $rows[$i - 1]; $b = $rows[$i]
        if ($a.Pid -ne $b.Pid -or $a.Event -in 'stop', 'logoff' -or $b.Event -eq 'start') {
            $inSleep = ($b.Event -eq 'suspend')
            continue   # gap: shutdown or restart
        }
        if ($inSleep) {
            if ($b.Event -in 'resume', 'stop', 'logoff') { $inSleep = $false }
            continue   # gap: sleep (ignore any hour rows logged before resume)
        }
        if ($b.Event -eq 'resume') { continue }   # gap: resume without prior suspend in window (-Since)
        $sec = ($b.Time - $a.Time).TotalSeconds
        if ($sec -gt 0) {
            $awake += $sec; $cpu += ($b.Cpu - $a.Cpu); $writes += ($b.Writes - $a.Writes)
        }
        if ($b.Event -eq 'suspend') { $inSleep = $true }
    }
    $hours = $awake / 3600
    $cpuPct = if ($awake -gt 0) { $cpu / $awake * 100 } else { 0 }
    $wph = if ($hours -gt 0) { $writes / $hours } else { 0 }
    $hourly = @($rows | Where-Object Event -eq 'hour'); if ($hourly.Count -eq 0) { $hourly = $rows }
    $wsMax = ($hourly | Measure-Object Ws -Maximum).Maximum
    $wsPeak = ($rows | Measure-Object Ws -Maximum).Maximum
    # a start not preceded (in this version's rows) by stop/logoff of the previous process = crash, kill or lost session
    $unexpected = 0
    for ($i = 1; $i -lt $rows.Count; $i++) { if ($rows[$i].Event -eq 'start' -and $rows[$i - 1].Event -notin 'stop', 'logoff') { $unexpected++ } }
    $span = ($rows[-1].Time - $rows[0].Time).TotalHours
    $from = $rows[0].Time
    $to = if ($rows[-1].Event -in 'stop', 'logoff') { $rows[-1].Time } else { $rows[-1].Time.AddHours(1) }
    $exclusiveEnd = $false
    if ($nextStart -and $nextStart -le $to) { $to = $nextStart; $exclusiveEnd = $true }
    $errs = @($errLines | Where-Object {
        $_ -match '^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) \[(?!recover)' -and
        [datetime]$Matches[1] -ge $from -and
        $(if ($exclusiveEnd) { [datetime]$Matches[1] -lt $to } else { [datetime]$Matches[1] -le $to })
    }).Count

    "=== $label   {0:MM-dd HH:mm} -> {1:MM-dd HH:mm}" -f $rows[0].Time, $rows[-1].Time
    "Rows: $($rows.Count)  span {0:N1} h  awake (measured) {1:N1} h  starts: {2}  unexpected restarts: {3}" -f $span, $hours, @($rows | Where-Object Event -eq 'start').Count, $unexpected
    "Memory (working set, upper bound): hourly max {0:N2} MB (any row {1:N2})   target <= 6 MB -> {2}" -f $wsMax, $wsPeak, $(if ($wsMax -le 6) { 'PASS' } else { 'CHECK (Task Manager value is lower)' })
    "CPU average (awake):              {0:N4} %          target < 0.1 % -> {1}" -f $cpuPct, $(if ($cpuPct -lt 0.1) { 'PASS' } else { 'FAIL' })
    $maxWrites = if ($label -like '*+p') { 60 } else { 20 }
    "Disk writes (awake):              {0:N1} per hour     target <= {2}   -> {1}" -f $wph, $(if ($wph -le $maxWrites) { 'PASS' } else { 'FAIL' }), $maxWrites
    "Errors in error.log (not recover): $errs"
    "Sleep / resume events: {0} / {1}" -f @($rows | Where-Object Event -eq 'suspend').Count, @($rows | Where-Object Event -eq 'resume').Count
    "--- per process (leak check: commit/handles should level off)"
    $rows | Group-Object Pid | ForEach-Object {
        $g = @($_.Group); $f = $g[0]; $l = $g[-1]
        "  pid {0}: {1:MM-dd HH:mm} -> {2:MM-dd HH:mm}  commit {3:N1} -> {4:N1} MB  handles {5} -> {6}  rows {7}  last event {8}" -f $f.Pid, $f.Time, $l.Time, $f.Commit, $l.Commit, $f.Handles, $l.Handles, $g.Count, $l.Event }
    ''
}

$groups = @($all | Group-Object Version | Sort-Object { $_.Group[0].Time })
for ($g = 0; $g -lt $groups.Count; $g++) {
    $nextStart = if ($g + 1 -lt $groups.Count) { $groups[$g + 1].Group[0].Time } else { $null }
    Report @($groups[$g].Group) ("v" + $groups[$g].Name) $nextStart
}

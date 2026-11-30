# Captures the stats window (1100x800, demo data copy, ui.ini removed) for month/day/year views in dark and light.
param([string]$Exe, [string]$Demo, [string]$Out)
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace CS -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool PrintWindow(System.IntPtr h, System.IntPtr hdc, uint flags); [DllImport("user32.dll")] public static extern bool MoveWindow(System.IntPtr h, int x, int y, int w, int hh, bool r); [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
[void][CS.U]::SetProcessDPIAware()
$cases = @(@('month-dark', '--view=2 --select=chrome.exe --theme=dark'), @('month-light', '--view=2 --select=chrome.exe --theme=light'),
           @('day', '--view=0 --select=chrome.exe --theme=dark'), @('year', '--view=3 --select=kakaotalk.exe --theme=dark'))
foreach ($c in $cases) {
  $data = Join-Path $env:TEMP ('cs-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
  $p = $null
  try {
    Copy-Item $Demo $data -Recurse
    Remove-Item (Join-Path $data 'ui.ini') -ErrorAction SilentlyContinue
    $p = Start-Process $Exe -ArgumentList ("--ui `"--data=$data`" " + $c[1]) -PassThru
    $h = [IntPtr]::Zero
    for ($i = 0; $i -lt 60 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh(); $h = $p.MainWindowHandle }
    if ($h -eq [IntPtr]::Zero) { throw "stats window did not open in time ($($c[0]))" }
    [void][CS.U]::MoveWindow($h, 0, 0, 1100, 800, $true)
    Start-Sleep 1.5
    $bmp = New-Object Drawing.Bitmap 1100, 800
    try {
      $g = [Drawing.Graphics]::FromImage($bmp)
      try { $hdc = $g.GetHdc(); try { [void][CS.U]::PrintWindow($h, $hdc, 2) } finally { $g.ReleaseHdc($hdc) } } finally { $g.Dispose() }
      $bmp.Save("$Out-$($c[0]).png")
    } finally { $bmp.Dispose() }
  } finally {
    if ($p -and -not $p.HasExited) { $p.Kill(); Start-Sleep -Milliseconds 300 }
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
  }
}

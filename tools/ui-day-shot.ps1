# Opens the day view, pages back -Back days with the prev button, and captures the window (timeline check).
param([string]$Exe, [string]$Demo, [string]$Out, [int]$Back = 4, [string]$Theme = 'dark')
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class DS {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool r);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public static IntPtr Find(IntPtr top, string text) {
    IntPtr found = IntPtr.Zero;
    EnumChildWindows(top, (h, l) => { var sb = new StringBuilder(64); GetWindowText(h, sb, 64); if (sb.ToString() == text) { found = h; return false; } return true; }, IntPtr.Zero);
    return found;
  }
}
'@
[void][DS]::SetProcessDPIAware()
$data = Join-Path $env:TEMP ('ds-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
Copy-Item $Demo $data -Recurse
Remove-Item (Join-Path $data 'ui.ini') -ErrorAction SilentlyContinue
$p = Start-Process $Exe -ArgumentList "--ui `"--data=$data`" --view=0 --theme=$Theme" -PassThru
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 60 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh(); $h = $p.MainWindowHandle }
[void][DS]::MoveWindow($h, 0, 0, 1100, 800, $true)
Start-Sleep 1
$bp = [DS]::Find($h, [string][char]0x25C0)
for ($k = 0; $k -lt $Back; $k++) { [void][DS]::SendMessage($bp, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Milliseconds 500 }
Start-Sleep 1
$bmp = New-Object Drawing.Bitmap 1100, 800; $g = [Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc(); [void][DS]::PrintWindow($h, $hdc, 2); $g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save($Out); $bmp.Dispose()
$p.Kill(); Start-Sleep -Milliseconds 300
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue

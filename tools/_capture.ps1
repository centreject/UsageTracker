# Shared Win32 window capture helpers for tools/snap.ps1, ui-shots.ps1, and ui-day-shot.ps1.
Add-Type -AssemblyName System.Drawing
if (-not ('UsageTrackerCapture' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class UsageTrackerCapture {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool r);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);

    public static IntPtr FindChildByText(IntPtr top, string text) {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(top, (h, l) => {
            var sb = new StringBuilder(64);
            GetWindowText(h, sb, 64);
            if (sb.ToString() == text) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@
}
[void][UsageTrackerCapture]::SetProcessDPIAware()

function Save-WindowPng {
    param([IntPtr]$Handle, [int]$Width, [int]$Height, [string]$Out)
    $bmp = New-Object Drawing.Bitmap $Width, $Height
    try {
        $g = [Drawing.Graphics]::FromImage($bmp)
        try {
            $hdc = $g.GetHdc()
            try { [void][UsageTrackerCapture]::PrintWindow($Handle, $hdc, 2) }   # PW_RENDERFULLCONTENT
            finally { $g.ReleaseHdc($hdc) }
        } finally { $g.Dispose() }
        $bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $bmp.Dispose() }
}

function Wait-MainWindow {
    param([Diagnostics.Process]$Proc, [int]$Tries = 60)
    $h = [IntPtr]::Zero
    for ($i = 0; $i -lt $Tries -and $h -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 100
        $Proc.Refresh()
        $h = $Proc.MainWindowHandle
    }
    return $h
}

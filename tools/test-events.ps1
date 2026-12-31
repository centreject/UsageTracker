# Automated event test: sends pause/resume, suspend/resume, time-change and lock/unlock messages
# to a recorder running on a throwaway data folder, then prints the recorded segments. Also deletes its tray icon from
# outside (the same state as a failed registration while Explorer is busy at logon) and checks that it comes back.
# First it checks with a real window and sound that a video on the monitor of the front window counts as being watched:
# a small window shows up for a few seconds without taking focus and plays a tone too quiet to hear.
# Usage: .\tools\test-events.ps1
param([string]$Data = "$PSScriptRoot\..\testdata-events")
$exe = Resolve-Path "$PSScriptRoot\..\bin\UsageTracker.exe"
Remove-Item -Recurse -Force $Data -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $Data | Out-Null
Add-Type -Namespace TE -Name U -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern System.IntPtr FindWindow(string c, string t); [DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr h, uint m, System.IntPtr w, System.IntPtr l);'

Add-Type -Namespace TE -Name Tray -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct IconId { public int cbSize; public System.IntPtr hWnd; public uint uID; public System.Guid guid; }
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct IconData {
  public int cbSize; public System.IntPtr hWnd; public uint uID, uFlags, uCallbackMessage; public System.IntPtr hIcon;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip; public uint dwState, dwStateMask;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo; public uint uVersion;
  [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle; public uint dwInfoFlags; public System.Guid guid; public System.IntPtr hBalloonIcon; }
[DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconId id, out RECT r);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
[DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint msg, ref IconData d);
public static bool Exists(System.IntPtr h) { var id = new IconId { cbSize = Marshal.SizeOf(typeof(IconId)), hWnd = h, uID = 1 }; RECT r; return Shell_NotifyIconGetRect(ref id, out r) == 0; }
public static bool Delete(System.IntPtr h) { var d = new IconData { cbSize = Marshal.SizeOf(typeof(IconData)), hWnd = h, uID = 1 }; return Shell_NotifyIcon(2, ref d); }
'@

# --- a video on the same monitor as the front window (Env.WatchedApp, asked through --probe)
$quietVideo = @'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @"
using System; using System.Drawing; using System.IO; using System.Runtime.InteropServices; using System.Windows.Forms;
public class QuietVideo : Form {
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
  protected override bool ShowWithoutActivation { get { return true; } }
  protected override CreateParams CreateParams { get { var c = base.CreateParams; c.ExStyle |= 0x08000008; return c; } }   // NOACTIVATE | TOPMOST
  public QuietVideo(bool keepScreenOn) {
    Text = "UsageTracker test"; StartPosition = FormStartPosition.Manual; var a = Screen.FromHandle(GetForegroundWindow()).WorkingArea;
    Bounds = new Rectangle(a.Left + 8, a.Bottom - 248, 320, 240);
    Shown += (s, e) => {
      const int n = 8000; var w = new MemoryStream(); var b = new BinaryWriter(w);   // 1 s, 100 Hz, peak 0.003 (-50 dB)
      b.Write("RIFF".ToCharArray()); b.Write(36 + n * 2); b.Write("WAVEfmt ".ToCharArray()); b.Write(16); b.Write((short)1); b.Write((short)1); b.Write(n); b.Write(n * 2); b.Write((short)2); b.Write((short)16);
      b.Write("data".ToCharArray()); b.Write(n * 2); for (int i = 0; i < n; i++) b.Write((short)(100 * Math.Sin(i * 2 * Math.PI * 100 / n)));
      w.Position = 0; new System.Media.SoundPlayer(w).PlayLooping();
      if (keepScreenOn) SetThreadExecutionState(0x80000002);   // what video players do
      var t = new Timer { Interval = 4000 }; t.Tick += (s2, e2) => Close(); t.Start();
    };
  }
}
"@
[Windows.Forms.Application]::Run((New-Object QuietVideo ($env:UT_KEEP_ON -eq '1')))
'@
function Test-Watched([bool]$keepOn) {
    $env:UT_KEEP_ON = if ($keepOn) { '1' } else { '0' }
    $v = Start-Process powershell -ArgumentList '-NoProfile', '-Sta', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($quietVideo))) -WindowStyle Hidden -PassThru
    $out = Join-Path $Data 'probe.txt'; $r = [pscustomobject]@{ Heard = $false; Watched = $false; KeptOn = $false }
    while (-not $v.HasExited) {
        Start-Process $exe -ArgumentList "--probe=`"$out`"" -Wait
        $l = Get-Content $out -Encoding UTF8
        if (($l | Where-Object { $_ -like 'audible pids: *' }) -match "\b$($v.Id)\b") {
            $r.Heard = $true
            if ($l -contains 'watched app: powershell.exe') { $r.Watched = $true }
            if ($l -contains 'screen kept on: True') { $r.KeptOn = $true }
        }
        Start-Sleep -Milliseconds 300
    }
    $r
}
$video = Test-Watched $true
"video on the monitor of the front window: $(if (-not $video.Heard) { 'SKIPPED (no sound device?)' } elseif ($video.Watched) { 'watched   -> PASS' } else { 'not watched   -> FAIL' })"
$music = Test-Watched $false
"only sound there (music): $(if (-not $music.Heard) { 'SKIPPED (no sound device?)' } elseif ($music.KeptOn) { 'SKIPPED (another program keeps the screen on; stop playing videos)' } elseif ($music.Watched) { 'watched   -> FAIL' } else { 'not watched   -> PASS' })"

$p = Start-Process $exe -ArgumentList "--data=`"$Data`" --tick=2 --flush=60 --idle=0" -PassThru
Start-Sleep 3
$h = [TE.U]::FindWindow('UsageTracker.Recorder', 'UsageTracker.Recorder|' + [IO.Path]::GetFullPath($Data).TrimEnd('\').ToLowerInvariant())
if ($h -eq [IntPtr]::Zero) { throw 'recorder window not found' }
function Send-Msg($name, [uint32]$msg, [int64]$w) {
    "{0}  {1}" -f (Get-Date -Format 'HH:mm:ss'), $name
    [void][TE.U]::PostMessage($h, $msg, [IntPtr]$w, [IntPtr]::Zero)
}
$had = [TE.Tray]::Exists($h); [void][TE.Tray]::Delete($h); $gone = -not [TE.Tray]::Exists($h)
Start-Sleep 5;  Send-Msg 'pause 15min (WM_COMMAND 20)'       0x0111 20
Start-Sleep 1;  $back = [TE.Tray]::Exists($h)   # the pause changed the tooltip
Start-Sleep 6;  Send-Msg 'resume (WM_COMMAND 23)'            0x0111 23
Start-Sleep 5;  Send-Msg 'suspend (PBT_APMSUSPEND)'          0x0218 4
Start-Sleep 6;  Send-Msg 'resume (PBT_APMRESUMEAUTOMATIC)'   0x0218 0x12
Start-Sleep 5;  Send-Msg 'lock (WTS_SESSION_LOCK)'           0x02B1 7
Start-Sleep 6;  Send-Msg 'unlock (WTS_SESSION_UNLOCK)'       0x02B1 8
Start-Sleep 5;  Send-Msg 'time change (WM_TIMECHANGE; no split unless clock moved >= 2s)' 0x001E 0
Start-Sleep 5;  Send-Msg 'close (WM_CLOSE)'                  0x0010 0
$p.WaitForExit(5000) | Out-Null
"exited: $($p.HasExited)"
"tray icon: shown $had, deleted from outside $gone, back after the next tooltip change $back   -> $(if ($had -and $gone -and $back) { 'PASS' } else { 'FAIL' })"
& "$PSScriptRoot\show-sessions.ps1" -Data $Data
if (Test-Path "$Data\error.log") { '--- error.log'; Get-Content "$Data\error.log" -Encoding UTF8 }

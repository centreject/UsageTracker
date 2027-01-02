using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace UsageTracker
{
    /// <summary>Tracker가 쓰는 바깥 세계(시계·창·입력·소리). 자체 시험에서 가짜로 바꿔 끼운다.</summary>
    interface IEnv
    {
        long Ts();                                // 단조 시계 (Stopwatch 단위)
        DateTime Now();                           // 벽시계
        uint IdleMs();                            // 마지막 입력 이후 경과
        IntPtr Foreground();
        string AppOf(IntPtr hwnd);                // 맨 앞 창 → 앱 ID (제외 대상이면 null)
        bool IsFullscreen(IntPtr hwnd);
        HashSet<string> AudioApps();              // 소리 내는 앱 ID
        HashSet<string> VisibleApps();            // 보이는 창이 있는 앱 ID
        string WatchedApp(IntPtr fg, HashSet<string> audioApps);   // 입력 없이, 맨 앞이 아닌 창으로 보고 있는 앱 (없으면 null)
        string NameOf(string appId);
        string PathOf(string appId);              // 앱의 실행 파일 경로 (모르면 null)
        List<AppInfo> NewApps { get; }
        void ResetApps();                         // 전체 초기화 후 앱 정보를 처음부터 다시 모은다
        void ForgetAudio(IEnumerable<string> ids); // 기록 삭제된 앱의 최근 소리 기억을 비운다
    }

    /// <summary>실제 Windows 구현.</summary>
    sealed class RealEnv : IEnv
    {
        readonly AppResolver apps;
        Dictionary<uint, AppResolver.ProcMeta> pathCache = new Dictionary<uint, AppResolver.ProcMeta>();

        public RealEnv(AppResolver apps) { this.apps = apps; }

        public long Ts() { return Stopwatch.GetTimestamp(); }

        /// <summary>
        /// 벽시계. .NET은 시간대를 한 번 읽고 기억하므로, 켜 둔 채 시간대를 바꾸면 DateTime.Now는 끝까지 옛 시간대다.
        /// Windows가 보여 주는 시각과 어긋나면 다시 읽게 한다.
        /// </summary>
        public DateTime Now()
        {
            DateTime now = DateTime.Now;
            if (Math.Abs((Native.LocalTime() - now).TotalMinutes) < 1) return now;
            TimeZoneInfo.ClearCachedData();
            return DateTime.Now;
        }

        public uint IdleMs() { return Math.Min(Native.IdleMilliseconds(), Gamepad.MsSinceInput()); }
        public IntPtr Foreground() { return Native.GetForegroundWindow(); }
        public string AppOf(IntPtr hwnd) { return apps.ForegroundApp(hwnd); }
        public string NameOf(string appId) { return apps.NameOf(appId); }
        public string PathOf(string appId) { return apps.PathOf(appId); }
        public List<AppInfo> NewApps { get { return apps.NewApps; } }
        public void ResetApps() { apps.Reset(); audioMemory.Clear(); }
        public void ForgetAudio(IEnumerable<string> ids) { audioMemory.Forget(ids); }

        // 최근 2분 30초 안에 소리가 들린 앱은 소리를 내는 중으로 본다 (1분 주기 두 번 + 여유)
        readonly AudioMemory audioMemory = new AudioMemory(Clock.MsToTs(150 * 1000));

        public HashSet<string> AudioApps()
        {
            pathCache = new Dictionary<uint, AppResolver.ProcMeta>();   // 주기 작업마다 새로 (pid 재사용 대비)
            var heard = new List<string>();
            foreach (uint pid in Audio.ActivePids())
            {
                string id = apps.RunningApp(pid, IntPtr.Zero, pathCache);
                if (id != null) heard.Add(id);
            }
            return audioMemory.Update(heard, Ts());
        }

        HashSet<uint> appWindowPids = new HashSet<uint>();   // 마지막으로 창을 훑었을 때 앱 창이 있던 프로세스
        long windowsSeenAt = long.MinValue;

        /// <summary>앱 창이 있는 프로세스 (프로세스 기록용). 방금 VisibleApps가 창을 훑었으면 그 결과를 함께 쓴다 (잠금 중에는 훑지 않는다).</summary>
        public HashSet<uint> AppWindowPids()
        {
            if (windowsSeenAt == long.MinValue || Ts() - windowsSeenAt > Clock.MsToTs(1000)) EachAppWindow((h, pid) => { }, null);
            return appWindowPids;
        }

        /// <summary>
        /// 보이는 앱 창마다 부른다: 주인 창이 없고, 도구 창이 아니고, 제목이 있고, 앱이 스스로 숨기지 않은 창. UWP 앱은 틀이 아닌 안쪽 프로세스로.
        /// any를 주면 그 조건에 들지 않아도 보이는 창이 있는 프로세스까지 모두 담는다.
        /// </summary>
        void EachAppWindow(Action<IntPtr, uint> found, HashSet<uint> any)
        {
            appWindowPids = new HashSet<uint>();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                uint pid = Native.WindowPid(h);
                if (any != null) any.Add(pid);
                if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
                if (Native.GetWindowTextLength(h) == 0) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && (cloaked & Native.DWM_CLOAKED_APP) != 0) return true;

                string cls = Native.ClassName(h);
                if (cls == "ApplicationFrameWindow")
                {
                    uint inner = AppResolver.InnerUwpPid(h, pid);
                    if (inner == 0) return true;
                    pid = inner;
                    if (any != null) any.Add(pid);
                }
                if (!AppResolver.IsShellWindow(cls)) appWindowPids.Add(pid);
                found(h, pid);
                return true;
            }, IntPtr.Zero);
            windowsSeenAt = Ts();
        }

        public HashSet<string> VisibleApps()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cache = pathCache;
            // 프로세스 스냅숏을 한 번만 떠서 CLI 판정·보호 프로세스 이름 폴백·실행기 캐시 정리에 공유한다
            List<CliApps.Proc> procs = null;
            Dictionary<uint, string> snapExes = null;
            try
            {
                procs = CliApps.Snapshot(out snapExes);
                apps.PruneHostCache(snapExes);
            }
            catch (Exception ex) { ErrorLog.Write("cli", ex); }

            var windowPids = new HashSet<uint>();   // 보이는 창이 하나라도 있는 프로세스 (CLI에서 뺀다)
            EachAppWindow((h, pid) =>
            {
                string id = apps.RunningApp(pid, h, cache, snapExes);
                if (id != null) set.Add(id);
            }, windowPids);

            // 터미널 안의 CLI 도구 (창이 없어서 위에서는 안 잡힌다)
            if (procs != null)
            {
                try
                {
                    foreach (uint pid in CliApps.Pick(procs, windowPids))
                    {
                        try
                        {
                            string id = apps.CliApp(pid, cache, snapExes);
                            if (id != null) set.Add(id);
                        }
                        catch (Exception ex) { ErrorLog.Write("cli", ex); }
                    }
                }
                catch (Exception ex) { ErrorLog.Write("cli", ex); }
            }
            return set;
        }

        /// <summary>
        /// 입력이 없을 때 "보고 있는" 앱: 소리를 내는 앱 가운데, 최소화되지 않은 창이 있고 그 창 가운데가 다른 창에
        /// 가려지지 않은 앱. 최소화·가려진 앱의 배경음악은 해당하지 않는다. 맨 앞 창과 같은 모니터에 있으면 화면을 켜 두라고
        /// 요청한 프로그램이 있을 때(영상 재생)만 친다: 작업 표시줄이나 다른 창을 누른 채 보는 영상은 세고, 옆에 띄워 둔 음악 앱은 세지 않는다.
        /// 자리 비움 기준을 넘었을 때만 불리므로 평소 부담은 없다.
        /// </summary>
        public string WatchedApp(IntPtr fg, HashSet<string> audioApps)
        {
            if (audioApps == null || audioApps.Count == 0) return null;
            IntPtr fgMon = fg == IntPtr.Zero ? IntPtr.Zero : Native.MonitorFromWindow(fg, 2 /*NEAREST*/);
            bool keptOn = Native.DisplayRequired();
            string found = null;
            var cache = pathCache;
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                if (!keptOn && fgMon != IntPtr.Zero && Native.MonitorFromWindow(h, 2) == fgMon) return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r) || r.Right - r.Left < 200 || r.Bottom - r.Top < 150) return true;
                var center = new Native.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
                if (Native.GetAncestor(Native.WindowFromPoint(center), Native.GA_ROOT) != h) return true;   // 가려짐

                uint pid = Native.WindowPid(h);
                if (Native.ClassName(h) == "ApplicationFrameWindow")
                {
                    uint inner = AppResolver.InnerUwpPid(h, pid);
                    if (inner == 0) return true;
                    pid = inner;
                }
                string id = apps.RunningApp(pid, h, cache);
                if (id != null && audioApps.Contains(id)) { found = id; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public bool IsFullscreen(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == Native.GetShellWindow() || hwnd == Native.GetDesktopWindow()) return false;
            string cls = Native.ClassName(hwnd);
            if (cls == "Progman" || cls == "WorkerW") return false;
            Native.RECT r;
            if (!Native.GetWindowRect(hwnd, out r)) return false;
            IntPtr mon = Native.MonitorFromWindow(hwnd, 2 /*MONITOR_DEFAULTTONEAREST*/);
            var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFO)) };
            if (!Native.GetMonitorInfo(mon, ref mi)) return false;
            return IsFullscreenRect(r, mi.rcMonitor, Native.IsZoomed(hwnd), Native.GetWindowLong(hwnd, Native.GWL_STYLE));
        }

        /// <summary>
        /// 모니터 전체를 덮는지 판정한다. 작업 표시줄이 없는 보조 모니터·자동 숨김 환경에서는
        /// 일반 최대화 창(제목 표시줄 + 크기 조절 테두리)도 모니터를 덮으므로 전체 화면에서 뺀다.
        /// </summary>
        internal static bool IsFullscreenRect(Native.RECT r, Native.RECT mon, bool zoomed, int style)
        {
            bool covers = r.Left <= mon.Left && r.Top <= mon.Top &&
                          r.Right >= mon.Right && r.Bottom >= mon.Bottom;
            if (!covers) return false;
            if (zoomed && (style & Native.WS_CAPTION) == Native.WS_CAPTION && (style & Native.WS_THICKFRAME) != 0)
                return false;
            return true;
        }
    }
}

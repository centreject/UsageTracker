using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

// Visual Studio는 저절로 붙이지만 csc.exe로 직접 빌드하면 붙지 않는 표시. 없으면 WinForms가 app.config의 PerMonitorV2를 무시해,
// 화면 배율이 125%여도 글자만 커지고 칸·아이콘은 100% 크기로 나온다 (T90)
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace UsageTracker
{
    /// <summary>
    /// 진입점. 기본은 기록 모드(트레이 상주). 옵션:
    ///   --ui              화면 모드 (통계 창). 트레이 더블클릭·"열기"가 이것으로 실행한다
    ///   --data=폴더       데이터 폴더 지정 (개발·시험용. 지정하면 자동 시작을 건드리지 않는다)
    ///   --tick=초 --flush=초 --idle=초   주기·자리 비움 기준을 바꾼다 (시험용)
    ///   --proc-clean      프로세스 기록을 정리하고 끝난다. 기록 모드가 하루 한 번 실행한다
    /// </summary>
    static class Program
    {
        static readonly IntPtr TimerTickId = (IntPtr)1, TimerIdleId = (IntPtr)2, TimerFlushId = (IntPtr)3, TimerPauseId = (IntPtr)4, TimerHealthId = (IntPtr)5, TimerUwpRetryId = (IntPtr)6, TimerForegroundId = (IntPtr)7, TimerProcId = (IntPtr)8;
        const uint IdlePollMs = 2000, ForegroundPollMs = 1000;

        static IntPtr hwnd;
        static Native.WndProc wndProc;           // GC 방지
        static Native.WinEventProc winEvent;     // GC 방지
        static IntPtr hook;
        static uint taskbarCreated;
        static Tracker tracker;
        static RealEnv env;
        static Tray tray;
        static Settings settings;
        static bool manageAutoStart;
        static string exePath;
        static uint tickMs = 60000, flushMs = 300000;
        static bool idleTimerOn, fgTimerOn;
        static int idleSecOverride = -1;

        [STAThread]
        static int Main(string[] args)
        {
            string defaultDataDir = NormalizeDataDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageTracker"));
            string dataDir = defaultDataDir;
            manageAutoStart = true;
            idleSecOverride = -1;
            bool ui = false, clean = false;
            foreach (var a in args)
            {
                if (a == "--ui") ui = true;
                else if (a == "--proc-clean") clean = true;
                else if (a == "--uninstall-cleanup")   // 제거 프로그램(Inno Setup)이 파일을 지우기 전에 부른다
                    return InstallInfo.UninstallCleanup(defaultDataDir, Assembly.GetExecutingAssembly().Location);
                else if (a.StartsWith("--probe="))
                {
                    Probe(a.Substring(8));
                    return 0;
                }
#if !NO_SELFTEST
                else if (a.StartsWith("--bench="))
                {
                    SelfTest.Bench(a.Substring(8));
                    return 0;
                }
                else if (a.StartsWith("--selftest"))
                {
                    string report = a.StartsWith("--selftest=") ? a.Substring(11)
                        : Path.Combine(Path.GetTempPath(), "UsageTracker-selftest.txt");
                    return SelfTest.Run(report, Array.Find(args, x => x.StartsWith("--seeds=")));
                }
#else
                else if (a.StartsWith("--selftest") || a.StartsWith("--bench="))
                {
                    return 2;   // NO_SELFTEST 빌드에서 시험 플래그가 운영 기록 모드로 떨어지지 않게 즉시 종료
                }
#endif
                if (a.StartsWith("--data="))
                {
                    string d = a.Substring(7).Trim();
                    if (d.Length > 0) { dataDir = NormalizeDataDir(d); manageAutoStart = false; }
                }
                else if (a.StartsWith("--tick=")) { int v; if (int.TryParse(a.Substring(7), out v)) tickMs = (uint)Math.Max(1, v) * 1000; }
                else if (a.StartsWith("--flush=")) { int v; if (int.TryParse(a.Substring(8), out v)) flushMs = (uint)Math.Max(1, v) * 1000; }
                else if (a.StartsWith("--idle=")) { int v; if (int.TryParse(a.Substring(7), out v)) idleSecOverride = Math.Max(0, v); }   // 0 = 자리 비움 판정 끔 (시험용)
            }
            Program.dataDir = dataDir;

            if (ui)
            {
                // 화면 모드: WinForms는 이 경로에서만 불러온다 (기록 모드 메모리에 영향 없음)
                Directory.CreateDirectory(dataDir);
                ErrorLog.Init(dataDir);
                return RunUi(dataDir, args);
            }
            if (clean)
            {
                ErrorLog.Init(dataDir);
                ProcCleaner.LowerPriority();
                return ProcCleaner.Run(dataDir, DateTime.Now);
            }

            bool created;
            // 중복 실행 방지는 데이터 폴더별로: 시험용 폴더(--data)로 띄운 기록 모드가 실제 기록 모드와 함께 돌 수 있게.
            // 기본 폴더 경로를 --data=로 명시한 경우에도 기본 뮤텍스와 같은 이름을 써 이중 실행을 막는다.
            bool isDefaultDir = string.Equals(dataDir.TrimEnd('\\'), defaultDataDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            string mutexName = isDefaultDir ? "Local\\UsageTracker.Recorder" : "Local\\UsageTracker.Recorder." + Fnv(dataDir.TrimEnd('\\').ToLowerInvariant());
            using (var mutex = new Mutex(true, mutexName, out created))
            {
                if (!created) return 1;   // 이미 실행 중
                Directory.CreateDirectory(dataDir);
                ErrorLog.Init(dataDir);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => ErrorLog.Write("unhandled", e.ExceptionObject as Exception ?? new Exception("unknown"));

                exePath = Assembly.GetExecutingAssembly().Location;
                settings = new Settings(dataDir);
                if (settings.IsNew) settings.Save();
                if (manageAutoStart)
                {
                    AutoStart.Apply(settings.AutoStart, exePath);
                    StartMenu.Ensure(exePath);   // 시작 메뉴에서 통계 창을 열 수 있게
                    InstallInfo.SyncVersion(exePath, Assembly.GetExecutingAssembly().GetName().Version.ToString(3));   // 앱 목록의 버전 (자체 업데이트 뒤)
                }

                var writer = new SessionWriter(dataDir);
                var resolver = new AppResolver(writer.LoadAppInfo(), dataDir);
                env = new RealEnv(resolver);
                tracker = new Tracker(env, writer);
                tracker.IdleThresholdMs = idleSecOverride == 0 ? int.MaxValue
                    : (idleSecOverride > 0 ? idleSecOverride : settings.IdleMinutes * 60) * 1000;
                tracker.TickIntervalMs = (int)tickMs;
                tracker.SetExcluded(settings.Exclude);   // 시작 전이라 목록만 정해 둔다

                CreateWindow();
                taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
                tray = new Tray(hwnd);
                tray.Add("사용 시간 기록");
                Native.WTSRegisterSessionNotification(hwnd, 0 /*NOTIFY_FOR_THIS_SESSION*/);

                winEvent = OnWinEvent;
                hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                    winEvent, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);

                Safe("start", tracker.Start);
                // 화면 꺼짐(모던 스탠바이·RDP 포함): 세션 기준 알림을 우선 구독하고, 실패 시에만 콘솔 알림으로 폴백
                displayStateGuid = Native.GUID_SESSION_DISPLAY_STATUS;
                IntPtr powerNotify = Native.RegisterPowerSettingNotification(hwnd, ref displayStateGuid, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/);
                if (powerNotify == IntPtr.Zero)
                {
                    displayStateGuid = Native.GUID_CONSOLE_DISPLAY_STATE;
                    powerNotify = Native.RegisterPowerSettingNotification(hwnd, ref displayStateGuid, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/);
                }
                UpdateIdleTimer();
                Safe("today", () => tracker.SeedTodayUsed(DateTime.Today, SessionWriter.TodayUsedSeconds(dataDir, DateTime.Now)));
                if (manageAutoStart)
                {
                    // 업데이트 확인: 켠 뒤 10분은 기다리고, 그 뒤 마지막 확인에서 일주일이 지났으면
                    var due = UpdateState.Load(dataDir).NextCheck;
                    var earliest = DateTime.Now.AddMinutes(10);
                    nextUpdateCheck = due > earliest ? due : earliest;
                }
                CleanupOldExe();
                UpdateTip();
                ApplyProcSetting();
                nextClean = DateTime.Now.AddMinutes(10);
                Native.SetTimer(hwnd, TimerTickId, tickMs, IntPtr.Zero);
                Native.SetTimer(hwnd, TimerFlushId, flushMs, IntPtr.Zero);
                Native.SetTimer(hwnd, TimerHealthId, 3600 * 1000, IntPtr.Zero);   // 자원 사용 기록 (1시간마다)
                Health.Init(dataDir);
                Native.TrimMemory();
                Health.Log("start");   // 시작 직후 메모리 정리 뒤에 기록 (정리 전 값은 일시적)

                Native.MSG msg;
                while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }

                Safe("shutdown", tracker.Shutdown);
                Health.Log("stop");
                Native.UnhookWinEvent(hook);
                Native.WTSUnRegisterSessionNotification(hwnd);
                if (powerNotify != IntPtr.Zero) Native.UnregisterPowerSettingNotification(powerNotify);
                tray.Remove();
            }
            return 0;
        }

        static string dataDir;
        static Guid displayStateGuid;

        /// <summary>경로를 절대 경로로 정규화한다. 드라이브 루트(C:\)를 제외하고 끝 역슬래시를 제거한다.</summary>
        internal static string NormalizeDataDir(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            if (root != null && full.Length > root.Length) full = full.TrimEnd('\\', '/');
            return full;
        }

        /// <summary>Windows CommandLineToArgvW 규칙에 맞춰 인자를 따옴표로 감싼다 (끝 역슬래시 이스케이프 포함).</summary>
        internal static string QuoteArg(string arg)
        {
            int bs = 0;
            for (int i = arg.Length - 1; i >= 0 && arg[i] == '\\'; i--) bs++;
            return "\"" + arg + new string('\\', bs) + "\"";
        }

        /// <summary>진단(--probe=파일): 소리 세션 상태와 지금 소리를 내는 pid, 보이는 앱의 ID(실행기 구분 포함), 맨 앞 앱, 입력이 없으면 보고 있는 것으로 칠 앱.</summary>
        static void Probe(string path)
        {
            var lines = new System.Collections.Generic.List<string>(Audio.Describe());
            lines.Add("audible pids: " + string.Join(",", Audio.ActivePids()));
            var resolver = new AppResolver(new System.Collections.Generic.Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase));
            var env = new RealEnv(resolver);
            foreach (var id in env.VisibleApps()) lines.Add("visible app: " + id + " = " + resolver.NameOf(id));
            IntPtr fg = Native.GetForegroundWindow();
            lines.Add("foreground app: " + resolver.ForegroundApp(fg));
            lines.Add("watched app: " + env.WatchedApp(fg, env.AudioApps()));
            lines.Add("screen kept on: " + Native.DisplayRequired());
            File.WriteAllLines(path, lines.ToArray(), new System.Text.UTF8Encoding(true));
        }

        internal static string Fnv(string s)
        {
            uint h = 2166136261;
            foreach (char c in s) { h ^= c; h *= 16777619; }
            return h.ToString("x8");
        }

        // 별도 메서드로 둬서, 기록 모드에서는 화면 모드 코드(WinForms)를 JIT하지도 불러오지도 않게 한다
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static int RunUi(string dir, string[] args)
        {
            return Ui.UiApp.Run(dir, args);
        }

        /// <summary>트레이에서 화면 모드를 연다 (같은 exe를 --ui로 실행). 셸을 거치지 않는다 (Native.StartProcess 참고).</summary>
        static void LaunchUi(string extra = "")
        {
            string args = "--ui" + extra + (manageAutoStart ? "" : " " + QuoteArg("--data=" + dataDir));
            if (!Native.StartProcess(exePath, QuoteArg(exePath) + " " + args, Path.GetDirectoryName(exePath)))
                Native.ShellExecute(IntPtr.Zero, "open", exePath, args, null, 1);   // 만일을 위한 대비
        }

        // ---------- 프로세스 기록 ----------

        static bool procOn;
        static DateTime nextClean = DateTime.MaxValue;

        /// <summary>설정에 맞춰 프로세스 기록을 켜거나 끈다. 꺼져 있으면 타이머도 객체도 만들지 않는다.</summary>
        static void ApplyProcSetting()
        {
            if (settings.ProcMonitor == procOn) return;
            Health.Log("stop");          // 켰을 때와 껐을 때의 자원 사용을 나눠 볼 수 있게 여기서 끊는다
            procOn = Health.ProcMonitor = settings.ProcMonitor;
            if (procOn)
            {
                StartProcMonitor();
                Native.SetTimer(hwnd, TimerProcId, tickMs / 6, IntPtr.Zero);   // 1분에 여섯 번 (시험에서 주기를 줄이면 함께 준다)
            }
            else
            {
                Native.KillTimer(hwnd, TimerProcId);
                tracker.UseProcMonitor(null);
            }
            Health.Log("start");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void StartProcMonitor()
        {
            tracker.UseProcMonitor(new ProcMonitor(env, new RealProcSource(env.AppWindowPids), dataDir));
        }

        /// <summary>
        /// 하루 한 번(켠 뒤 10분, 그다음은 자정 10분 뒤) 프로세스 기록을 정리하는 프로세스를 잠깐 띄운다: 끝난 날의 자리 비움 값을 계산하고
        /// 보관 기간이 지난 파일을 지운다. 기능을 꺼도 남은 기록의 보관 기간은 지킨다. 전체 화면(게임·영상) 중에는 미룬다.
        /// </summary>
        static void MaybeClean()
        {
            if (DateTime.Now < nextClean || tracker.ForegroundFullscreen) return;
            nextClean = DateTime.Today.AddDays(1).AddMinutes(10);
            if (procOn || Directory.GetFiles(dataDir, ProcFormat.AllFiles).Length > 0) StartClean(dataDir, exePath, !manageAutoStart);
        }

        internal static void StartClean(string dir, string exe, bool passDir)
        {
            if (!Native.StartProcess(exe, QuoteArg(exe) + " --proc-clean" + (passDir ? " " + QuoteArg("--data=" + dir) : ""), Path.GetDirectoryName(exe)))
                ErrorLog.Write("proc-clean", new System.ComponentModel.Win32Exception());
        }

        static bool oldExePending = true;

        /// <summary>
        /// 업데이트 때 이름만 바꿔 둔 옛 실행 파일(UsageTracker.exe*.old)을 지운다. 업데이트 직후 시작하면 옛 프로세스가
        /// 아직 끝나는 중이라 지우지 못할 수 있어서, 다 지울 때까지 주기 작업(1분)마다 다시 해 본다.
        /// </summary>
        static void CleanupOldExe()
        {
            if (!oldExePending) return;
            Safe("update-cleanup", () =>
            {
                bool left = false;
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(exePath), "UsageTracker.exe*.old"))
                    try { File.Delete(f); } catch { left = true; }
                oldExePending = left;
            });
        }

        static void CreateWindow()
        {
            wndProc = WindowProc;
            var wc = new Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX)),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                hInstance = Native.GetModuleHandle(null),
                lpszClassName = RecorderLink.ClassName
            };
            Native.RegisterClassEx(ref wc);
            // 보이지 않는 일반 창 (TaskbarCreated 방송을 받으려면 메시지 전용 창이면 안 된다)
            hwnd = Native.CreateWindowEx(0, wc.lpszClassName, RecorderLink.Title(dataDir), 0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        }

        static void OnWinEvent(IntPtr h, uint evt, IntPtr window, int idObject, int idChild, uint thread, uint time)
        {
            Safe("foreground", () =>
            {
                // 알림은 늦게 도착할 수 있다: 그사이 닫힌 창(캡처 화면, 작업 전환 등)을 믿지 말고 지금 맨 앞 창을 쓴다
                IntPtr fg = Native.GetForegroundWindow();
                if (fg != IntPtr.Zero) window = fg;
                tracker.OnForeground(window);
                UpdateIdleTimer();
                // UWP 창(ApplicationFrameWindow)이 막 뜰 때 안쪽 앱이 아직 없으면 0.5초 뒤 한 번 더 확인한다
                if (!tracker.HasActiveApp && window != IntPtr.Zero && Native.ClassName(window) == "ApplicationFrameWindow")
                    Native.SetTimer(hwnd, TimerUwpRetryId, 500, IntPtr.Zero);
                UpdateTip();
            });
        }

        static string lastTip;

        /// <summary>상태 문구가 바뀌었을 때만 트레이 툴팁을 고친다.</summary>
        static void UpdateTip()
        {
            string tip = "사용 시간 기록\n" + tracker.StatusText();
            string used = FormatTodayUsed(tracker.TodayUsedSeconds());
            if (used.Length > 0) tip += "\n오늘 사용 " + used;
            if (tip == lastTip) return;
            lastTip = tip;
            tray.Update(tip);
        }

        internal static string FormatTodayUsed(double seconds)
        {
            return SessionFormat.FormatMinutes(seconds, "", "");
        }

        static IntPtr WindowProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                switch (msg)
                {
                    case Native.WM_TIMER:
                        OnTimer(wParam);
                        return IntPtr.Zero;

                    case Tray.CallbackMessage:
                        int ev = unchecked((int)lParam.ToInt64()) & 0xFFFF;
                        if (ev == Native.WM_RBUTTONUP) { OnMenu(); UpdateIdleTimer(); UpdateTip(); }
                        else if (ev == Native.WM_LBUTTONDBLCLK) LaunchUi();
                        return IntPtr.Zero;

                    case Native.WM_WTSSESSION_CHANGE:
                        int code = unchecked((int)wParam.ToInt64());
                        if (code == Native.WTS_SESSION_LOCK || code == Native.WTS_CONSOLE_DISCONNECT || code == Native.WTS_REMOTE_DISCONNECT)
                            tracker.SetLocked(true);
                        else if (code == Native.WTS_SESSION_UNLOCK || code == Native.WTS_CONSOLE_CONNECT || code == Native.WTS_REMOTE_CONNECT)
                        {
                            if (code == Native.WTS_REMOTE_CONNECT) tracker.SetDisplayOff(false);   // 물리 콘솔 꺼짐 상태가 RDP 세션을 막지 않게
                            tracker.SetLocked(false);
                        }
                        UpdateIdleTimer();
                        UpdateTip();
                        return IntPtr.Zero;

                    case Native.WM_POWERBROADCAST:
                        int pbt = unchecked((int)wParam.ToInt64());
                        if (pbt == Native.PBT_APMSUSPEND) { if (tracker.SetSuspended(true)) Health.Log("suspend"); }
                        else if (pbt == Native.PBT_APMRESUMEAUTOMATIC || pbt == Native.PBT_APMRESUMESUSPEND) { if (tracker.SetSuspended(false)) Health.Log("resume"); }
                        else if (pbt == Native.PBT_POWERSETTINGCHANGE)
                        {
                            Guid setting; int state;
                            if (Native.ReadPowerSetting(lParam, out setting, out state) && setting == displayStateGuid)
                                tracker.SetDisplayOff(state == 0);   // 2(어둡게)는 켜짐으로 본다
                        }
                        UpdateIdleTimer();
                        UpdateTip();
                        return (IntPtr)1;

                    case Native.WM_TIMECHANGE:
                        if (tracker.OnTimeChanged()) { UpdateIdleTimer(); UpdateTip(); }
                        return IntPtr.Zero;

                    case Native.WM_QUERYENDSESSION:
                        return (IntPtr)1;

                    case RecorderLink.WM_CLOSE: // 외부에서 정상 종료를 요청할 때 (설치·업데이트 스크립트, 시험)
                        Native.PostQuitMessage(0);
                        return IntPtr.Zero;

                    case RecorderLink.WM_COMMAND: // 메뉴와 같은 명령 (CmdErrors처럼 창을 여는 명령은 제외)
                        int c = unchecked((int)wParam.ToInt64()) & 0xFFFF;
                        if (c != Tray.CmdErrors) { Execute(c); UpdateIdleTimer(); UpdateTip(); }
                        return IntPtr.Zero;

                    case RecorderLink.WM_COPYDATA: // 화면 모드의 기록 삭제·초기화 요청
                        int op; string[] ids;
                        if (!RecorderLink.ParseData(lParam, out op, out ids)) return IntPtr.Zero;
                        if (op == RecorderLink.OpDelete) tracker.DeleteApps(ids);
                        else tracker.ResetAll();
                        if (ProcFiles.PurgePending(dataDir)) StartClean(dataDir, exePath, !manageAutoStart);
                        UpdateIdleTimer();
                        UpdateTip();
                        return (IntPtr)1;

                    case Native.WM_ENDSESSION:
                        if (wParam != IntPtr.Zero) { tracker.Shutdown(); Health.Log("logoff"); tray.Remove(); }
                        return IntPtr.Zero;
                }
                if (msg == taskbarCreated && taskbarCreated != 0)
                {
                    lastTip = null;
                    tray.Add("사용 시간 기록");   // 탐색기가 재시작되면 아이콘을 다시 등록
                    UpdateTip();
                    return IntPtr.Zero;
                }
            }
            catch (Exception ex) { ErrorLog.Write("wndproc", ex); }
            return Native.DefWindowProc(h, msg, wParam, lParam);
        }

        static void OnTimer(IntPtr id)
        {
            if (id == TimerTickId)
            {
                tracker.Tick();
                UpdateIdleTimer();
                UpdateTip();   // 오늘 사용 시간 (분 단위라 1분에 한 번이면 충분)
                Safe("update", MaybeCheckUpdate);
                Safe("proc-clean", MaybeClean);
                CleanupOldExe();
                Native.TrimMemory();   // 매분 비운다: 저장 때(5분)만 비우면 작업 메모리가 6~7MB로 머문다 (가속 시험 2026-12-01). 줄어드는 CPU는 1분에 약 2ms뿐
            }
            else if (id == TimerIdleId)
            {
                if (tracker.IdlePoll()) { UpdateIdleTimer(); UpdateTip(); }
            }
            else if (id == TimerFlushId)
            {
                tracker.Flush();
                UpdateIdleTimer();   // 잔 공백이나 바뀐 시각을 저장 전에 나누면서 상태가 바뀌었을 수 있다
                Native.TrimMemory();
            }
            else if (id == TimerProcId)
            {
                tracker.CheckProcesses();
            }
            else if (id == TimerHealthId)
            {
                Health.Log("hour");
            }
            else if (id == TimerPauseId)
            {
                Native.KillTimer(hwnd, TimerPauseId);
                if (tracker.IsPaused && tracker.PauseUntil != DateTime.MaxValue)
                {
                    tracker.SetPause(0);
                    UpdateIdleTimer();
                    UpdateTip();
                }
            }
            else if (id == TimerUwpRetryId)
            {
                Native.KillTimer(hwnd, TimerUwpRetryId);
                if (!tracker.HasActiveApp) tracker.OnForeground(Native.GetForegroundWindow());
                UpdateIdleTimer();
                UpdateTip();
            }
            else if (id == TimerForegroundId)
            {
                IntPtr cur = Native.GetForegroundWindow();
                bool retryUwp = cur != IntPtr.Zero && Native.ClassName(cur) == "ApplicationFrameWindow";
                if (tracker.PollForeground(retryUwp)) UpdateTip();
                UpdateIdleTimer();   // 다시 확인 기한(10초)이 지나면 타이머를 끈다
            }
        }

        static DateTime nextUpdateCheck = DateTime.MaxValue;

        /// <summary>
        /// 일주일에 한 번 업데이트 확인 프로세스를 띄운다. 기록 모드 자신은 네트워크를 쓰지 않는다.
        /// 켠 직후(10분)·자리 비움·잠금·전체 화면(게임·영상) 중에는 미룬다.
        /// </summary>
        static void MaybeCheckUpdate()
        {
            if (!manageAutoStart || !settings.UpdateCheck || DateTime.Now < nextUpdateCheck) return;
            if (tracker.NeedsIdlePoll || tracker.IsLocked || tracker.ForegroundFullscreen) return;
            var due = UpdateState.Load(dataDir).NextCheck;
            if (due > DateTime.Now) { nextUpdateCheck = due; return; }
            nextUpdateCheck = DateTime.Now + UpdateState.RetryAfterFailure;   // 확인 프로세스가 결과를 적으면 그때 다시 읽는다
            LaunchUi(" --update-check");
        }

        /// <summary>상태에 따라 짧은 확인 타이머(자리 비움 복귀, 앱 없는 맨 앞 창)를 켜고 끈다.</summary>
        static void UpdateIdleTimer()
        {
            bool want = tracker.NeedsIdlePoll;
            if (want != idleTimerOn)
            {
                if (want) Native.SetTimer(hwnd, TimerIdleId, IdlePollMs, IntPtr.Zero);
                else Native.KillTimer(hwnd, TimerIdleId);
                idleTimerOn = want;
            }
            want = tracker.NeedsForegroundPoll;
            if (want != fgTimerOn)
            {
                if (want) Native.SetTimer(hwnd, TimerForegroundId, ForegroundPollMs, IntPtr.Zero);
                else Native.KillTimer(hwnd, TimerForegroundId);
                fgTimerOn = want;
            }
        }

        static void OnMenu()
        {
            bool autoOn = settings.AutoStart && !(manageAutoStart && AutoStart.DisabledInWindows());
            int cmd = tray.ShowMenu(tracker.StatusText(), tracker.IsPaused, autoOn, manageAutoStart, ErrorLog.Count);
            Execute(cmd);
        }

        /// <summary>트레이 메뉴 명령 실행. WM_COMMAND로도 받는다 (화면 모드·시험 스크립트용).</summary>
        static void Execute(int cmd)
        {
            switch (cmd)
            {
                case Tray.CmdPause15: Pause(15); break;
                case Tray.CmdPause60: Pause(60); break;
                case Tray.CmdPauseForever: Pause(-1); break;
                case Tray.CmdResume:
                    Native.KillTimer(hwnd, TimerPauseId);
                    tracker.SetPause(0);
                    break;
                case Tray.CmdAutoStart:
                    if (!manageAutoStart) break;
                    bool currentlyOn = settings.AutoStart && !AutoStart.DisabledInWindows();
                    settings.AutoStart = !currentlyOn;
                    settings.Save();
                    AutoStart.Apply(settings.AutoStart, exePath, true);   // 사용자가 직접 고름
                    break;
                case Tray.CmdErrors:
                    if (ErrorLog.FilePath != null && File.Exists(ErrorLog.FilePath))
                    {
                        string q = "\"" + ErrorLog.FilePath + "\"";
                        if (!Native.StartProcess(null, "notepad.exe " + q, null))
                            Native.ShellExecute(IntPtr.Zero, "open", "notepad.exe", q, null, 1);
                    }
                    break;
                case Tray.CmdUpdateCheck:
                    LaunchUi(" --update-check --manual");   // 결과(새 버전 없음 포함)를 창으로 알려 준다
                    break;
                case Tray.CmdOpen:
                    LaunchUi();
                    break;
                case Tray.CmdFlush:
                    tracker.Flush();
                    break;
                case Tray.CmdSettings:
                    LaunchUi(" --settings");
                    break;
                case Tray.CmdReloadSettings:
                {
                    bool wasAuto = settings.AutoStart;
                    settings = new Settings(dataDir);
                    if (idleSecOverride < 0) tracker.IdleThresholdMs = settings.IdleMinutes * 60 * 1000;
                    tracker.SetExcluded(settings.Exclude);
                    ApplyProcSetting();
                    // 설정 창에서 자동 시작을 꺼짐→켜짐으로 바꿨을 때만 Windows 쪽 "사용 안 함"을 덮어쓴다
                    if (manageAutoStart) AutoStart.Apply(settings.AutoStart, exePath, settings.AutoStart && !wasAuto);
                    break;
                }
                case Tray.CmdExit:
                    Native.PostQuitMessage(0);
                    break;
            }
        }

        static void Pause(int minutes)
        {
            tracker.SetPause(minutes);
            if (minutes > 0) Native.SetTimer(hwnd, TimerPauseId, (uint)minutes * 60000, IntPtr.Zero);
        }

        static void Safe(string context, Action a)
        {
            try { a(); }
            catch (Exception ex) { ErrorLog.Write(context, ex); }
        }
    }
}

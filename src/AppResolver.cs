using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UsageTracker
{
    sealed class AppInfo
    {
        public string Id;        // exe 파일명 소문자 (예: chrome.exe). 바탕화면은 "::desktop"
        public string Name;      // 원래 이름 (FileDescription → ProductName → exe 파일명)
        public string Path;
        public DateTime FirstSeen;
    }

    /// <summary>창·프로세스를 앱 ID로 바꾼다. 앱 정보(이름)는 ID당 한 번만 읽는다.</summary>
    sealed class AppResolver
    {
        public const string DesktopId = "::desktop";

        // 집계에서 빼는 시스템 화면 프로세스
        static readonly HashSet<string> ShellExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lockapp.exe", "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe",
            "shellexperiencehost.exe", "shellhost.exe", "textinputhost.exe", "logonui.exe",
            "consent.exe", "dwm.exe", "csrss.exe", "winlogon.exe",
            // 예약 작업 호스트: 가끔 보이는 창을 띄워 실행 시간에 잡히지만 사용자가 쓰는 앱이 아니다
            "taskhostw.exe",
            // UWP 틀: 안쪽 앱을 찾으면 그 앱으로 바뀌고, 못 찾을 때(앱이 막 뜨는 중)만 여기 걸린다
            "applicationframehost.exe"
        };

        /// <summary>창이 보여도 사용자가 쓰는 앱이 아닌 시스템 화면 프로세스인지.</summary>
        public static bool IsShell(string exeName) { return ShellExes.Contains(exeName); }

        // explorer.exe 창 중 앱으로 치지 않는 것 (작업 표시줄, 작업 전환 등)
        static readonly HashSet<string> ExplorerShellClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
            "MultitaskingViewFrame", "ForegroundStaging", "TaskListThumbnailWnd", "#32768"
        };

        static bool IsDesktop(string cls) { return cls == "Progman" || cls == "WorkerW"; }

        /// <summary>바탕 화면·작업 표시줄처럼 탐색기가 늘 띄워 두는 창인지.</summary>
        public static bool IsShellWindow(string cls) { return IsDesktop(cls) || ExplorerShellClasses.Contains(cls); }

        public struct ProcMeta { public string Path; public long CreateTime; }
        sealed class HostCacheEntry { public long CreateTime; public Tuple<string, string> Target; }

        readonly uint ownPid = (uint)Native.GetCurrentProcessId();
        // CLI 도구 판정에서 자기 exe를 빼는 데 쓴다 (창 있는 앱 집계에서는 통계 창도 센다)
        readonly string ownExe = System.Reflection.Assembly.GetExecutingAssembly().Location;
        readonly Dictionary<string, AppInfo> known;                       // ID → 정보 (appinfo.tsv)
        readonly Dictionary<string, AppInfo> byPath = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<uint, HostCacheEntry> hostCache = new Dictionary<uint, HostCacheEntry>();   // 실행기(node·python 등) PID별 명령줄 결과 캐시 (생성 시각으로 PID 재사용 구분)
        readonly List<AppInfo> newApps = new List<AppInfo>();

        public const string CollisionFile = "appid-collisions.tsv";
        readonly string collisionLog;            // null이면 기록 안 함 (진단·시험)
        HashSet<string> loggedCollisions;        // 이미 적은 "ID|경로" (파일에서 처음 한 번 읽음)

        public AppResolver(Dictionary<string, AppInfo> knownApps, string dataDir = null)
        {
            known = knownApps;
            if (dataDir != null) collisionLog = System.IO.Path.Combine(dataDir, CollisionFile);
        }

        /// <summary>아직 appinfo.tsv에 저장하지 않은 새 앱. 저장 후 비운다.</summary>
        public List<AppInfo> NewApps { get { return newApps; } }

        public void Reset()
        {
            known.Clear();
            byPath.Clear();
            hostCache.Clear();
            newApps.Clear();
            loggedCollisions = null;   // 전체 초기화가 파일도 지운다
        }

        /// <summary>종료된 프로세스의 실행기 명령줄 캐시를 정리한다 (1분 주기 스냅숏 기준).</summary>
        public void PruneHostCache(Dictionary<uint, string> alivePids)
        {
            if (hostCache.Count == 0 || alivePids == null) return;
            var dead = new List<uint>();
            foreach (var pid in hostCache.Keys) if (!alivePids.ContainsKey(pid)) dead.Add(pid);
            foreach (var pid in dead) hostCache.Remove(pid);
        }

        /// <summary>앱 ID의 실행 파일 경로 (모르면 null).</summary>
        public string PathOf(string id)
        {
            AppInfo a;
            return known.TryGetValue(id, out a) ? a.Path : null;
        }

        public string NameOf(string id)
        {
            AppInfo a;
            return id != null && known.TryGetValue(id, out a) ? a.Name : id;
        }

        /// <summary>맨 앞 창의 앱 ID. 집계 제외 대상이면 null.</summary>
        public string ForegroundApp(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;
            uint pid = Native.WindowPid(hwnd);
            if (pid == 0 || pid == ownPid) return null;

            string cls = Native.ClassName(hwnd);
            if (IsDesktop(cls)) return Desktop();

            long createTime;
            string path = PathOf(ref pid, hwnd, cls, out createTime);
            if (path == null) return null;   // 통계 창(같은 exe의 화면 모드)도 보는 동안은 활성으로 센다. 기록 모드 자신(ownPid)만 뺀다
            string exe = System.IO.Path.GetFileName(path);
            if (ShellExes.Contains(exe)) return null;
            if (exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && ExplorerShellClasses.Contains(cls)) return null;
            return Register(path, pid, createTime);
        }

        /// <summary>실행 시간 집계용 앱 ID. explorer.exe·시스템 화면·기록 모드 자신은 null (통계 창은 셈).</summary>
        public string RunningApp(uint pid, IntPtr hwnd, Dictionary<uint, ProcMeta> pathCache, Dictionary<uint, string> snapExes = null)
        {
            if (pid == 0 || pid == ownPid) return null;
            ProcMeta meta;
            if (!pathCache.TryGetValue(pid, out meta))
            {
                long ct;
                string p = ProcessPath(pid, out ct, snapExes);
                meta = new ProcMeta { Path = p, CreateTime = ct };
                pathCache[pid] = meta;
            }
            if (meta.Path == null) return null;
            string exe = System.IO.Path.GetFileName(meta.Path);
            if (ShellExes.Contains(exe) || exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return null;
            return Register(meta.Path, pid, meta.CreateTime);
        }

        /// <summary>
        /// 터미널에서 실행 중인 CLI 도구의 앱 ID. 창 있는 앱과 섞이지 않게 "cli:" 접두어를 붙인다
        /// (예: Claude CLI의 claude.exe와 Claude 데스크톱 앱의 claude.exe를 구분).
        /// </summary>
        public string CliApp(uint pid, Dictionary<uint, ProcMeta> pathCache = null, Dictionary<uint, string> snapExes = null)
        {
            if (pid == 0 || pid == ownPid) return null;
            ProcMeta meta;
            if (pathCache == null || !pathCache.TryGetValue(pid, out meta))
            {
                long ct;
                string p = ProcessPath(pid, out ct, snapExes);
                meta = new ProcMeta { Path = p, CreateTime = ct };
                if (pathCache != null) pathCache[pid] = meta;
            }
            if (meta.Path == null || IsSelf(meta.Path)) return null;
            string exeName = System.IO.Path.GetFileName(meta.Path);
            bool isHost = HostApps.IsHost(exeName);
            Tuple<string, string> target = isHost ? HostTarget(exeName, pid, meta.CreateTime) : null;
            string id = target != null
                ? "cli:" + exeName.ToLowerInvariant() + ":" + target.Item1.ToLowerInvariant()
                : "cli:" + exeName.ToLowerInvariant();
            AppInfo a;
            if (!known.TryGetValue(id, out a))
            {
                string hostOrApp = ReadName(meta.Path);
                string name;
                if (target != null)
                {
                    string shown = target.Item2 != null ? SafeNameWithoutExtension(target.Item1) : target.Item1;
                    name = shown + " (" + hostOrApp + ")";
                }
                else
                {
                    name = hostOrApp + " (CLI)";
                }
                a = new AppInfo { Id = id, Name = name, Path = meta.Path, FirstSeen = DateTime.Now };
                known[id] = a;
                newApps.Add(a);
            }
            return a.Id;
        }

        static string SafeNameWithoutExtension(string name)
        {
            try
            {
                return System.IO.Path.GetExtension(name).Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(name) : name;
            }
            catch (ArgumentException) { return name; }
        }

        bool IsSelf(string path)
        {
            return string.Equals(path, ownExe, StringComparison.OrdinalIgnoreCase);
        }

        string Desktop()
        {
            if (!known.ContainsKey(DesktopId))
            {
                var a = new AppInfo { Id = DesktopId, Name = "바탕화면", Path = "", FirstSeen = DateTime.Now };
                known[DesktopId] = a;
                newApps.Add(a);
            }
            return DesktopId;
        }

        internal string Register(string path, uint pid, long createTime)
        {
            AppInfo a;
            string exeName = System.IO.Path.GetFileName(path);
            if (pid != 0 && HostApps.IsHost(exeName))
            {
                string hostId = RegisterHost(path, exeName, pid, createTime);
                if (hostId != null) return hostId;
            }
            if (byPath.TryGetValue(path, out a)) return a.Id;

            string id = IdOf(path);
            if (!known.TryGetValue(id, out a))
            {
                a = new AppInfo { Id = id, Name = ReadName(path), Path = path, FirstSeen = DateTime.Now };
                known[id] = a;
                newApps.Add(a);
            }
            else if (!string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)
                && System.IO.Path.IsPathRooted(path) && File.Exists(path)
                && (string.IsNullOrEmpty(a.Path) || !File.Exists(a.Path)))
            {
                // 스토어·Electron 앱 업데이트로 exe 경로가 바뀌면 최신 경로로 갱신 (아이콘·파일 위치 열기 유지)
                a.Path = path;
                newApps.Add(a);
            }
            else NoteCollision(a, path);
            byPath[path] = a;
            return a.Id;
        }

        /// <summary>
        /// 앱 ID는 exe 파일명이라 다른 앱이 같은 이름(launcher.exe 등)이면 한 앱으로 합쳐진다.
        /// 두 경로가 모두 있고 원래 이름이 다르면 appid-collisions.tsv에 한 번 적는다 (ID 규칙을 바꿀지 판단할 자료).
        /// 같은 앱의 버전 폴더(이름 같음)나 업데이트로 옛 경로가 없어진 경우는 적지 않는다. 경로마다 실행당 한 번만 본다(byPath).
        /// </summary>
        void NoteCollision(AppInfo a, string path)
        {
            if (collisionLog == null || string.IsNullOrEmpty(a.Path)
                || string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (!System.IO.Path.IsPathRooted(path) || !File.Exists(path) || !File.Exists(a.Path)) return;
                string name = ReadName(path);
                if (string.Equals(name, a.Name, StringComparison.OrdinalIgnoreCase)) return;
                if (loggedCollisions == null)
                {
                    loggedCollisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (File.Exists(collisionLog))
                        foreach (var line in File.ReadAllLines(collisionLog, Encoding.UTF8))
                        {
                            var p = line.Split('\t');
                            if (p.Length >= 5) loggedCollisions.Add(p[1] + "|" + p[4]);
                        }
                }
                if (!loggedCollisions.Add(a.Id + "|" + path)) return;
                string row = SessionFormat.FormatTime(DateTime.Now) + "\t" + a.Id + "\t" + SessionFormat.Clean(a.Path) + "\t" + SessionFormat.Clean(a.Name)
                    + "\t" + SessionFormat.Clean(path) + "\t" + SessionFormat.Clean(name) + "\r\n";
                File.AppendAllText(collisionLog, row, AtomicFile.Utf8NoBom);
            }
            catch (Exception ex) { ErrorLog.Write("appid-collision", ex); }
        }

        /// <summary>
        /// 앱 ID: exe 파일명 소문자. 실행 중에 이름만 바뀐 옛 실행 파일(자체 업데이트가 남기는 "X.exe.old",
        /// "X.exe.20261209141236.old")은 원래 이름 "x.exe"로 본다. 그러지 않으면 업데이트 직후 열려 있던 통계 창이 다른 앱으로 기록된다.
        /// </summary>
        internal static string IdOf(string path)
        {
            string name = System.IO.Path.GetFileName(path).ToLowerInvariant();
            if (name.EndsWith(".old", StringComparison.Ordinal))
            {
                int exe = name.IndexOf(".exe.", StringComparison.Ordinal);
                if (exe > 0) return name.Substring(0, exe + 4);
            }
            return name;
        }

        /// <summary>실행기 exe(java·python 등)는 실행 대상별 ID: "python.exe:bot.py". 대상을 못 찾으면 null (exe 단위로 기록).</summary>
        string RegisterHost(string hostPath, string exeName, uint pid, long createTime)
        {
            var target = HostTarget(exeName, pid, createTime);
            if (target == null) return null;
            string id = exeName.ToLowerInvariant() + ":" + target.Item1.ToLowerInvariant();
            AppInfo a;
            if (!known.TryGetValue(id, out a))
            {
                string host = ReadName(hostPath);
                string shown = target.Item2 != null ? SafeNameWithoutExtension(target.Item1) : target.Item1;
                a = new AppInfo { Id = id, Name = shown + " (" + host + ")", Path = target.Item2 ?? hostPath, FirstSeen = DateTime.Now };
                known[id] = a;
                newApps.Add(a);
            }
            return a.Id;
        }

        Tuple<string, string> HostTarget(string exeName, uint pid, long createTime)
        {
            if (createTime != 0)
            {
                HostCacheEntry ce;
                if (hostCache.TryGetValue(pid, out ce) && ce.CreateTime == createTime) return ce.Target;
                var t = HostApps.Target(exeName, HostApps.CommandLine(pid));
                hostCache[pid] = new HostCacheEntry { CreateTime = createTime, Target = t };
                return t;
            }
            return HostApps.Target(exeName, HostApps.CommandLine(pid));
        }

        /// <summary>
        /// 원래 이름: 스토어(패키지) 앱은 매니페스트의 표시 이름(현지화) → FileDescription → ProductName → exe 파일명.
        /// FileDescription이 "Notepad.exe"처럼 파일명 모양이면 건너뛴다.
        /// </summary>
        static string ReadName(string path)
        {
            try
            {
                string pkg = PackagedApps.ReadDisplayName(path);
                if (!string.IsNullOrWhiteSpace(pkg)) return pkg.Trim();
                if (File.Exists(path))
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    string d = vi.FileDescription;
                    if (!string.IsNullOrWhiteSpace(d) && !d.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return d.Trim();
                    if (!string.IsNullOrWhiteSpace(vi.ProductName)) return vi.ProductName.Trim();
                }
            }
            catch { }
            return WithoutExe(System.IO.Path.GetFileName(path));
        }

        /// <summary>버전 정보가 없는 exe(Unity 게임 등)는 파일 이름이 앱 이름이 되므로 ".exe"를 떼고 보여 준다.</summary>
        internal static string WithoutExe(string name)
        {
            return name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        /// <summary>실행 시간에 넣지 않는 앱 (바탕화면, 탐색기 셸).</summary>
        public static bool CountsAsRunning(string id)
        {
            return id != null && id != DesktopId && !id.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>창의 실제 프로세스 경로. UWP(ApplicationFrameHost)는 안쪽 앱 프로세스로 pid도 함께 바꾼다.</summary>
        string PathOf(ref uint pid, IntPtr hwnd, string cls, out long createTime)
        {
            if (cls == "ApplicationFrameWindow")
            {
                uint inner = InnerUwpPid(hwnd, pid);
                if (inner != 0) pid = inner;
            }
            return ProcessPath(pid, out createTime, null);
        }

        public static uint InnerUwpPid(IntPtr frame, uint framePid)
        {
            uint found = 0;
            Native.EnumChildWindows(frame, (h, l) =>
            {
                uint p = Native.WindowPid(h);
                if (p != 0 && p != framePid) { found = p; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>프로세스 exe 경로. 열 수 없는 보호 프로세스는 exe 파일명만 돌려준다.</summary>
        public static string ProcessPath(uint pid)
        {
            long ct;
            return ProcessPath(pid, out ct, null);
        }

        internal static string ProcessPath(uint pid, out long createTime, Dictionary<uint, string> snapExes)
        {
            createTime = 0;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    long exit, kernel, user;
                    if (!Native.GetProcessTimes(h, out createTime, out exit, out kernel, out user)) createTime = 0;
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (Native.QueryFullProcessImageName(h, 0, sb, ref size)) return sb.ToString();
                }
                finally { Native.CloseHandle(h); }
            }
            string exe;
            if (snapExes != null && snapExes.TryGetValue(pid, out exe)) return exe;
            return ExeNameFromSnapshot(pid);
        }

        static string ExeNameFromSnapshot(uint pid)
        {
            IntPtr snap = Native.CreateToolhelp32Snapshot(0x2 /*TH32CS_SNAPPROCESS*/, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return null;
            try
            {
                var e = new Native.PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(Native.PROCESSENTRY32)) };
                if (!Native.Process32First(snap, ref e)) return null;
                do { if (e.th32ProcessID == pid) return e.szExeFile; }
                while (Native.Process32Next(snap, ref e));
                return null;
            }
            finally { Native.CloseHandle(snap); }
        }
    }
}

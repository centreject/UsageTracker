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
            // UWP 틀: 안쪽 앱을 찾으면 그 앱으로 바뀌고, 못 찾을 때(앱이 막 뜨는 중)만 여기 걸린다
            "applicationframehost.exe"
        };

        // explorer.exe 창 중 앱으로 치지 않는 것 (작업 표시줄, 작업 전환 등)
        static readonly HashSet<string> ExplorerShellClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
            "MultitaskingViewFrame", "ForegroundStaging", "TaskListThumbnailWnd", "#32768"
        };

        public struct ProcMeta { public string Path; public long CreateTime; }
        sealed class HostCacheEntry { public long CreateTime; public Tuple<string, string> Target; }

        readonly uint ownPid = (uint)Native.GetCurrentProcessId();
        // CLI 도구 판정에서 자기 exe를 빼는 데 쓴다 (창 있는 앱 집계에서는 통계 창도 센다)
        readonly string ownExe = System.Reflection.Assembly.GetExecutingAssembly().Location;
        readonly Dictionary<string, AppInfo> known;                       // ID → 정보 (appinfo.tsv)
        readonly Dictionary<string, AppInfo> byPath = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<uint, HostCacheEntry> hostCache = new Dictionary<uint, HostCacheEntry>();   // 실행기(node·python 등) PID별 명령줄 결과 캐시 (생성 시각으로 PID 재사용 구분)
        readonly List<AppInfo> newApps = new List<AppInfo>();

        public AppResolver(Dictionary<string, AppInfo> knownApps)
        {
            known = knownApps;
        }

        /// <summary>아직 appinfo.tsv에 저장하지 않은 새 앱. 저장 후 비운다.</summary>
        public List<AppInfo> NewApps { get { return newApps; } }

        public void Reset()
        {
            known.Clear();
            byPath.Clear();
            hostCache.Clear();
            newApps.Clear();
        }

        /// <summary>종료된 프로세스의 실행기 명령줄 캐시를 정리한다 (1분 주기 스냅숏 기준).</summary>
        public void PruneHostCache(Dictionary<uint, string> alivePids)
        {
            if (hostCache.Count == 0 || alivePids == null) return;
            var dead = new List<uint>();
            foreach (var pid in hostCache.Keys) if (!alivePids.ContainsKey(pid)) dead.Add(pid);
            foreach (var pid in dead) hostCache.Remove(pid);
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
            if (cls == "Progman" || cls == "WorkerW") return Desktop();

            long createTime;
            string path = PathOf(pid, hwnd, cls, out createTime);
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

        string Register(string path, uint pid, long createTime)
        {
            AppInfo a;
            string exeName = System.IO.Path.GetFileName(path);
            if (pid != 0 && HostApps.IsHost(exeName))
            {
                string hostId = RegisterHost(path, exeName, pid, createTime);
                if (hostId != null) return hostId;
            }
            if (byPath.TryGetValue(path, out a)) return a.Id;

            string id = System.IO.Path.GetFileName(path).ToLowerInvariant();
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
            byPath[path] = a;
            return a.Id;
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
                string pkg = PackagedAppName(path);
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
            return System.IO.Path.GetFileName(path);
        }

        /// <summary>WindowsApps 아래 패키지 앱이면 AppxManifest.xml의 DisplayName을 현지화해서 돌려준다.</summary>
        static string PackagedAppName(string path)
        {
            const string marker = @"\WindowsApps\";
            int i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int start = i + marker.Length;
            int end = path.IndexOf('\\', start);
            if (end < 0) return null;
            string fullName = path.Substring(start, end - start);           // 패키지 전체 이름 (폴더명)
            string manifest = System.IO.Path.Combine(path.Substring(0, end), "AppxManifest.xml");
            if (!File.Exists(manifest)) return null;

            string xml = File.ReadAllText(manifest);
            string identity = Attr(xml, "<Identity", "Name");
            string display = Element(xml, "<Properties>", "DisplayName");
            if (string.IsNullOrEmpty(display)) return null;
            if (!display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return display;
            if (identity == null) return null;

            string res = display.Substring("ms-resource:".Length);
            string uri = res.StartsWith("//") ? "ms-resource:" + res
                       : res.StartsWith("/") ? "ms-resource://" + identity + res
                       : res.Contains("/") ? "ms-resource://" + identity + "/" + res
                       : "ms-resource://" + identity + "/Resources/" + res;
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString("@{" + fullName + "?" + uri + "}", sb, (uint)sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0)
                return sb.ToString();
            return null;
        }

        static string Attr(string xml, string tag, string attr)
        {
            int t = xml.IndexOf(tag, StringComparison.Ordinal);
            if (t < 0) return null;
            int close = xml.IndexOf('>', t);
            int a = xml.IndexOf(attr + "=\"", t, StringComparison.Ordinal);
            if (a < 0 || a > close) return null;
            a += attr.Length + 2;
            int e = xml.IndexOf('"', a);
            return e > a ? xml.Substring(a, e - a) : null;
        }

        static string Element(string xml, string parentTag, string name)
        {
            int p = xml.IndexOf(parentTag, StringComparison.Ordinal);
            if (p < 0) return null;
            int s = xml.IndexOf("<" + name + ">", p, StringComparison.Ordinal);
            if (s < 0) return null;
            s += name.Length + 2;
            int e = xml.IndexOf("</" + name + ">", s, StringComparison.Ordinal);
            return e > s ? xml.Substring(s, e - s).Trim() : null;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder outBuf, uint cch, IntPtr reserved);

        /// <summary>실행 시간에 넣지 않는 앱 (바탕화면, 탐색기 셸).</summary>
        public static bool CountsAsRunning(string id)
        {
            return id != null && id != DesktopId && !id.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>창의 실제 프로세스 경로. UWP(ApplicationFrameHost)는 안쪽 앱 프로세스를 찾는다.</summary>
        string PathOf(uint pid, IntPtr hwnd, string cls, out long createTime)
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

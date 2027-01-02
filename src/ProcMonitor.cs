using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace UsageTracker
{
    /// <summary>
    /// 프로세스 기록 (설정에서 켰을 때만 만든다). 창이 없는 백그라운드 프로그램까지, 실행 파일 경로마다 CPU·메모리를 1분마다 적고
    /// 새로 뜨고 끝난 프로세스를 10초마다 적는다. 기록만 하고 판단은 보는 사람이 한다.
    ///   Check  (10초마다)  새로 뜬 프로세스와 끝난 프로세스. 프로세스 번호 목록만 읽어 가볍다
    ///   Minute (1분마다)   프로그램마다 쓴 CPU, PC 전체의 CPU·GPU
    /// 사용 중·자리 비움은 여기서 적지 않는다: 자리 비움은 나중에 되감아 정해지므로 통계 창이 사용 기록과 시각을 맞춰 구한다.
    /// Tracker가 상태 변화(일시정지·절전·저장·삭제)를 알려 준다. 프로세스와 GPU는 IProcSource로만 본다.
    /// </summary>
    sealed class ProcMonitor
    {
        /// <summary>마지막 입력 뒤 이만큼 지나면 적게 쓰는 프로그램까지 적는다 (자리를 비운 직후 몇 분도 촘촘히 남게 자리 비움 판정보다 이르다).</summary>
        public const int FineAfterMs = 60 * 1000;
        /// <summary>1분 기록 기준: 코어 하나의 몇 %를 썼을 때부터 적는지.</summary>
        public const double CoarseCpu = 1.0, FineCpu = 0.1;
        /// <summary>
        /// 새 프로세스의 핸들을 잠깐 잡아 두면 금방 끝나도 끝난 시각과 쓴 CPU를 정확히 읽을 수 있다.
        /// 빌드처럼 짧은 프로세스가 몰려도 핸들이 급히 늘지 않게 수를 제한한다.
        /// </summary>
        public const int MaxHandles = 32;

        /// <summary>돌고 있는 프로세스 하나.</summary>
        sealed class Proc
        {
            public uint Pid, ParentPid;
            public long Created;       // FILETIME
            public DateTime Start;
            public Prog Prog, Parent;  // Parent는 시작할 때 살아 있던 부모 프로그램 (모르면 null)
            public bool ParentDeleted; // 부모였던 앱의 기록을 지웠음
            public long Cpu;           // 지난번에 본 누적 CPU
            public IntPtr Handle;
            public int Minutes;        // 1분 기록을 몇 번 지났는지
            public bool Logged;        // 시작 줄을 오늘 파일에 적었는지
        }

        /// <summary>실행 파일 하나 (같은 경로의 프로세스를 합친다).</summary>
        sealed class Prog
        {
            public string Key, Name, Path;
            public int Id;             // 0 = 아직 번호 없음
            public bool Shell;         // 창이 떠도 사용자가 쓰는 앱이 아닌 시스템 화면
            public bool Excluded;
            public bool Window;        // 마지막으로 적은 창 유무
            // 이번 1분
            public long Cpu, Ram; public int Live; public bool HasWindow;
            // 이번 시간
            public double HourCpu, HourMax, HourRam, HourRamMax, HourBack; public int HourMinutes, HourWindow;

            public void ClearHour() { HourCpu = HourMax = HourRam = HourRamMax = HourBack = 0; HourMinutes = HourWindow = 0; }
        }

        public int TickIntervalMs = 60 * 1000;

        readonly IEnv env;
        readonly IProcSource source;
        readonly ProcWriter writer;
        readonly string dir;
        readonly int cores = Environment.ProcessorCount;

        readonly Dictionary<uint, Proc> procs = new Dictionary<uint, Proc>();
        readonly Dictionary<string, Prog> progs = new Dictionary<string, Prog>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // 목록에 있는 프로그램의 번호
        int lastId, handles;
        HashSet<string> excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool wanted, started, paused;      // wanted인데 started가 아니면 목록 파일을 읽지 못한 것: 다음 확인 때 다시 시작한다
        DateTime day;                      // 시작 줄을 적어 둔 날
        long lastTs = long.MinValue;       // 마지막 1분 기록
        bool based; long basedTs;          // 프로그램별 CPU의 기준값이 있는지, 언제 잡았는지
        PcSample pc; long pcTs;            // PC 전체의 기준값 (null = 없음)
        DateTime hour; int hourFrom = -1, hourTo;   // 모으고 있는 1시간 요약 (-1 = 없음)

        public ProcMonitor(IEnv env, IProcSource source, string dataDir)
        {
            this.env = env;
            this.source = source;
            dir = dataDir;
            writer = new ProcWriter(dataDir);
        }

        // ---------- 시작·상태 ----------

        public void Start()
        {
            wanted = true;
            Ready();
        }

        bool Ready()
        {
            if (started || !wanted) return started;
            ids.Clear();
            foreach (var g in ProcFiles.LoadList(dir))
            {
                if (g.Id > lastId) lastId = g.Id;
                if (!g.Deleted) ids[g.Key] = g.Id;
            }
            started = true;
            pc = source.Pc();
            pcTs = lastTs = env.Ts();
            if (!paused) Scan();
            return true;
        }

        /// <summary>모으던 1시간 요약을 적고 핸들을 닫는다. 저장은 부른 쪽이 한다.</summary>
        public void Stop()
        {
            wanted = false;
            if (!started) return;
            FinishMinute();
            started = false;
            WriteHour();
            foreach (var p in procs.Values) Release(p);
            procs.Clear();
            progs.Clear();
        }

        /// <summary>마지막 1분 기록 뒤로 쓴 것까지 적는다 (끝낼 때, 일시정지할 때). 그사이 알림 없이 잤으면 적지 않는다.</summary>
        void FinishMinute() { if (!paused && !Slept(env.Ts())) Programs(env.Ts(), env.Now()); }

        bool Slept(long ts) { return ts - lastTs > Clock.MsToTs(TickIntervalMs * 3L); }

        /// <summary>일시정지 중에는 프로그램을 하나도 적지 않는다 (PC 전체 줄만 일시정지 표시와 함께 남긴다).</summary>
        public void SetPaused(bool value)
        {
            if (paused == value) return;
            if (started && value) FinishMinute();
            paused = value;
            if (!started) return;
            if (!value) { Scan(); return; }
            based = false;
            foreach (var p in procs.Values) Release(p);
        }

        /// <summary>절전에서 돌아왔다: 잔 시간으로 나누지 않도록 기준값을 다시 잡는다.</summary>
        public void Resume()
        {
            pc = null;
            based = false;
            source.ForgetGpu();
        }

        /// <summary>기록하지 않을 프로그램의 경로. 이름만 같은 다른 폴더의 프로그램은 계속 기록한다.</summary>
        public void SetExcluded(HashSet<string> paths)
        {
            if (excluded.SetEquals(paths)) return;
            excluded = paths;
            var changed = new List<Prog>();
            foreach (var g in progs.Values) if (excluded.Contains(g.Key) != g.Excluded) changed.Add(g);
            if (changed.Count == 0) return;
            if (started) WriteHour();      // 제외하기 전까지 쓴 것은 남긴다
            foreach (var g in changed) g.Excluded = !g.Excluded;
            if (started && !paused) Begin(env.Now());
        }

        // ---------- 10초마다 ----------

        public void Check()
        {
            if (!Ready() || paused) return;
            var alive = source.Pids();
            if (alive.Count == 0) return;   // 읽지 못함
            DateTime now = env.Now();
            NewDay(now);
            List<ProcSample> fresh = null;
            HashSet<uint> closed = null;    // 열어서 읽을 수 없는 새 프로세스 (SYSTEM 등)
            foreach (uint pid in alive)
            {
                if (pid == 0 || procs.ContainsKey(pid)) continue;
                var s = source.Open(pid);
                if (s != null) (fresh ?? (fresh = new List<ProcSample>())).Add(s);
                else (closed ?? (closed = new HashSet<uint>())).Add(pid);
            }
            if (closed != null)
                foreach (var s in source.All())
                    if (closed.Contains(s.Pid)) (fresh ?? (fresh = new List<ProcSample>())).Add(s);
            if (fresh != null)
            {
                foreach (var s in fresh) Add(s, 0);
                LogStarts(now);   // 그사이 끝난 부모를 지우기 전에: 부모를 찾을 수 있게
            }
            EndMissing(alive, now);
        }

        // ---------- 1분마다 ----------

        public void Minute()
        {
            if (!Ready()) return;
            long ts = env.Ts();
            DateTime now = env.Now();
            if (Slept(ts)) Resume();   // 절전 알림 없이 잔 공백
            lastTs = ts;
            Total(ts, now);
            if (!paused) Programs(ts, now);
        }

        void Total(long ts, DateTime now)
        {
            if (pc != null && TooSoon(ts - pcTs)) return;
            var s = source.Pc();
            var last = pc;
            double sec = Seconds(ts - pcTs);
            pc = s; pcTs = ts;
            if (last == null) return;
            double total = s.CpuTotal - last.CpuTotal, idle = s.CpuIdle - last.CpuIdle;
            double cpu = total > 0 && idle >= 0 ? Percent(1 - idle / total) : double.NaN;
            double gpu = double.NaN, video = double.NaN;
            var before = new Dictionary<string, long>();
            foreach (var e in last.Gpu) before[e.Key] = e.Busy;
            foreach (var e in s.Gpu)
            {
                long b;
                if (!before.TryGetValue(e.Key, out b) || e.Busy < b) continue;   // 새로 찾은 엔진, 또는 드라이버가 다시 시작됨
                // 더하지 않고 가장 바쁜 엔진을 쓴다: 같은 장치가 어댑터 둘로 잡히기도 한다
                double v = Percent((e.Busy - b) / 1e7 / sec);
                if (e.Video) { if (!(v <= video)) video = v; }
                else if (!(v <= gpu)) gpu = v;
            }
            writer.Total(now, cpu, gpu, video, env.IdleMs() / 1000, cores, paused);
        }

        /// <summary>기준값을 막 잡았으면(켠 직후, 일시정지를 푼 직후) 재지 않고 다음 1분에 합친다: 짧은 구간의 %는 들쭉날쭉하다.</summary>
        bool TooSoon(long ts) { return ts < Clock.MsToTs(TickIntervalMs / 6); }

        static double Percent(double ratio) { return Math.Max(0, Math.Min(100, ratio * 100)); }
        static double Seconds(long ts) { return (double)ts / Stopwatch.Frequency; }

        void Programs(long ts, DateTime now)
        {
            if (based && TooSoon(ts - basedTs)) return;
            var all = source.All();
            if (all.Count == 0) return;
            NewDay(now);
            var thisHour = now.Date.AddHours(now.Hour);
            if (hourFrom >= 0 && thisHour != hour) WriteHour();

            bool measured = based;
            // 켠 직후처럼 1분보다 짧은 구간도 1분으로 나눈다: %가 늘 "그 1분 동안 쓴 양"이 되어 더하면 쓴 CPU 시간이 된다
            double sec = Math.Max(Seconds(ts - basedTs), TickIntervalMs / 1000.0);
            Read(all, now);
            based = true; basedTs = ts;
            if (measured)
            {
                if (hourFrom < 0) { hour = thisHour; hourFrom = now.Minute; }
                hourTo = now.Minute;
            }

            double limit = env.IdleMs() >= FineAfterMs ? FineCpu : CoarseCpu;
            List<string> gone = null;
            foreach (var g in progs.Values)
            {
                if (measured && !g.Excluded && (g.Live > 0 || g.Cpu > 0 || g.Window))
                {
                    double cpuSec = g.Cpu / 1e7, pct = cpuSec / sec * 100, ram = g.Ram / 1048576.0;
                    // 창 유무가 바뀐 분에는 적게 썼어도 적는다: 그래야 창이 있던 시간을 그날 파일만으로 알 수 있다
                    if (pct >= limit || g.HasWindow != g.Window) writer.Minute(now, IdOf(g, now, false), pct, ram, g.HasWindow);
                    g.Window = g.HasWindow;
                    g.HourCpu += cpuSec;
                    if (pct > g.HourMax) g.HourMax = pct;
                    g.HourRam += ram;
                    if (ram > g.HourRamMax) g.HourRamMax = ram;
                    if (!g.HasWindow) g.HourBack += cpuSec;
                    g.HourMinutes++;
                    if (g.HasWindow) g.HourWindow++;
                }
                if (g.Live == 0 && g.HourMinutes == 0 && !g.Window) (gone ?? (gone = new List<string>())).Add(g.Key);
                g.Cpu = g.Ram = 0; g.Live = 0; g.HasWindow = false;
            }
            if (gone != null) foreach (var k in gone) progs.Remove(k);
        }

        /// <summary>모든 프로세스를 한 번 훑어 표를 맞추고, 프로그램마다 지난번 뒤로 쓴 CPU를 모은다.</summary>
        void Read(List<ProcSample> all, DateTime now)
        {
            var windows = source.WindowPids();
            var alive = new HashSet<uint>();
            bool fresh = false;
            foreach (var s in all)
            {
                if (s.Pid == 0) continue;
                alive.Add(s.Pid);
                Proc p;
                if (procs.TryGetValue(s.Pid, out p) && p.Created != s.Created) { End(p, now); p = null; }   // 같은 번호를 다시 받은 다른 프로세스
                if (p == null) { p = Add(Opened(s), based ? 0 : s.Cpu); fresh = true; }
                else if (!based) p.Cpu = s.Cpu;
                var g = p.Prog;
                g.Cpu += Math.Max(0, s.Cpu - p.Cpu);
                p.Cpu = s.Cpu;
                g.Ram += s.Ram;
                g.Live++;
                if (!g.Shell && windows.Contains(s.Pid)) g.HasWindow = true;
                if (++p.Minutes > 1) Release(p);
            }
            if (fresh) LogStarts(now);
            EndMissing(alive, now);
        }

        /// <summary>1분 기록이 10초 확인보다 먼저 본 새 프로세스도 핸들을 잡아 둔다 (열 수 없으면 훑은 값 그대로).</summary>
        ProcSample Opened(ProcSample s)
        {
            var o = source.Open(s.Pid);
            if (o == null) return s;
            if (o.Created == s.Created) return o;
            source.Close(o.Handle);
            return s;
        }

        /// <summary>
        /// 시작할 때와 일시정지를 풀 때: 이미 돌고 있는 프로세스를 적고 CPU 기준값을 잡는다.
        /// 일시정지하는 동안 끝난 프로세스는 끝 줄 없이 지운다 (언제 끝났는지 모른다).
        /// </summary>
        void Scan()
        {
            var all = source.All();
            if (all.Count == 0) return;
            DateTime now = env.Now();
            var alive = new Dictionary<uint, long>();
            foreach (var s in all) alive[s.Pid] = s.Created;
            foreach (var p in new List<Proc>(procs.Values))
            {
                long created;
                if (alive.TryGetValue(p.Pid, out created) && created == p.Created) continue;
                Release(p);
                procs.Remove(p.Pid);
            }
            foreach (var s in all)
            {
                Proc p;
                if (s.Pid == 0) continue;
                if (procs.TryGetValue(s.Pid, out p)) p.Cpu = s.Cpu; else Add(s, s.Cpu);
            }
            Begin(now);
            based = true; basedTs = env.Ts();
        }

        // ---------- 프로세스 하나 ----------

        /// <summary>표에 넣는다. cpu는 기준값: 새로 뜬 것은 0(시작한 뒤 쓴 것을 모두 센다), 전부터 돌던 것은 지금 값.</summary>
        Proc Add(ProcSample s, long cpu)
        {
            var p = new Proc { Pid = s.Pid, ParentPid = s.ParentPid, Created = s.Created, Cpu = cpu, Prog = ProgramOf(s) };
            p.Start = s.Created > 0 ? DateTime.FromFileTime(s.Created) : env.Now();
            if (s.Handle != IntPtr.Zero)
            {
                if (handles < MaxHandles) { p.Handle = s.Handle; handles++; }
                else source.Close(s.Handle);
            }
            procs[s.Pid] = p;
            return p;
        }

        Prog ProgramOf(ProcSample s)
        {
            var id = ProcProgram.Identify(s, source.PathOf);
            Prog g;
            if (!progs.TryGetValue(id.Key, out g))
                progs[id.Key] = g = new Prog { Key = id.Key, Name = id.Name, Path = id.Path, Excluded = excluded.Contains(id.Key), Shell = AppResolver.IsShell(id.Name) };
            return g;
        }

        /// <summary>아직 적지 않은 시작 줄을 모두 적는다.</summary>
        void LogStarts(DateTime now)
        {
            bool first = ids.Count == 0;   // 기능을 처음 켰거나 전체 초기화한 뒤
            foreach (var p in procs.Values)
            {
                if (p.Logged || p.Prog.Excluded) continue;
                Proc parent;
                // 번호는 다시 쓰이므로, 자식보다 늦게 시작한 것은 부모가 아니다
                if (p.Parent == null && !p.ParentDeleted && procs.TryGetValue(p.ParentPid, out parent) && parent != p && parent.Created <= p.Created) p.Parent = parent.Prog;
                int parentId = p.ParentDeleted ? ProcFormat.ParentDeleted : p.Parent == null ? ProcFormat.ParentUnknown
                    : excluded.Contains(p.Parent.Key) ? ProcFormat.ParentExcluded : IdOf(p.Parent, now, first);
                writer.Started(now, p.Start, IdOf(p.Prog, now, first), p.Pid, parentId);
                p.Logged = true;
            }
        }

        int IdOf(Prog g, DateTime now, bool first)
        {
            if (g.Id == 0 && !ids.TryGetValue(g.Key, out g.Id))
            {
                g.Id = ids[g.Key] = ++lastId;
                writer.Program(g.Id, g.Name, g.Path, now, first);
            }
            return g.Id;
        }

        void EndMissing(HashSet<uint> alive, DateTime now)
        {
            List<Proc> gone = null;
            foreach (var p in procs.Values) if (!alive.Contains(p.Pid)) (gone ?? (gone = new List<Proc>())).Add(p);
            if (gone != null) foreach (var p in gone) End(p, now);
        }

        void End(Proc p, DateTime now)
        {
            DateTime end = now;
            double cpuSec = double.NaN;
            long exit, cpu;
            if (p.Handle != IntPtr.Zero && source.Ended(p.Handle, out exit, out cpu))
            {
                end = DateTime.FromFileTime(exit);
                cpuSec = cpu / 1e7;
                if (based) p.Prog.Cpu += Math.Max(0, cpu - p.Cpu);   // 1분 기록 사이에 끝나도 쓴 CPU는 센다
            }
            Release(p);
            procs.Remove(p.Pid);
            if (p.Logged && !p.Prog.Excluded) writer.Ended(now, end, IdOf(p.Prog, now, false), p.Pid, p.Start, cpuSec);
        }

        void Release(Proc p)
        {
            if (p.Handle == IntPtr.Zero) return;
            source.Close(p.Handle);
            p.Handle = IntPtr.Zero;
            handles--;
        }

        /// <summary>날이 바뀌면 새 파일에 처음부터 다시 적는다: 며칠째 켜져 있는 것까지 그날 파일만 읽고 알 수 있게.</summary>
        void NewDay(DateTime now) { if (now.Date != day) Begin(now); }

        /// <summary>돌고 있는 프로세스를 실제 시작 시각으로 모두 다시 적는다 (B 줄). 이미 열려 있던 창도 첫 1분에 한 줄 남게 창 유무는 "없음"부터.</summary>
        void Begin(DateTime now)
        {
            day = now.Date;
            writer.Begin(now);
            foreach (var p in procs.Values) p.Logged = false;
            foreach (var g in progs.Values) g.Window = false;
            LogStarts(now);
        }

        void WriteHour()
        {
            if (hourFrom < 0) return;
            writer.Hour(hour, hourFrom, hourTo);
            foreach (var g in progs.Values)
            {
                if (g.HourCpu > 0 && !g.Excluded)
                    writer.HourRow(hour, IdOf(g, hour, false), g.HourCpu, g.HourMax, g.HourRam / g.HourMinutes, g.HourRamMax, g.HourBack, g.HourMinutes, g.HourWindow, cores);
                g.ClearHour();
            }
            hourFrom = -1;
        }

        // ---------- 저장·삭제 ----------

        public void Flush() { writer.Flush(); }

        /// <summary>파일에서 지운 프로그램을 잊는다. 돌고 있는 것은 새 번호로 지금부터 다시 적는다.</summary>
        public void Deleted(HashSet<string> paths)
        {
            foreach (var path in paths)
            {
                ids.Remove(path);
                Prog g;
                if (progs.TryGetValue(path, out g)) { g.Id = 0; g.Window = false; g.ClearHour(); }
            }
            foreach (var p in procs.Values)
            {
                if (paths.Contains(p.Prog.Key)) p.Logged = false;
                if (p.Parent != null && paths.Contains(p.Parent.Key)) { p.Parent = null; p.ParentDeleted = true; }
            }
            if (started && !paused) LogStarts(env.Now());
        }

        /// <summary>파일을 모두 지웠다: 목록부터 다시 적는다. 번호는 이어서 쓴다: 막 계산하던 정리 프로세스가 옛 번호를 써도 다른 프로그램이 되지 않게.</summary>
        public void Reset()
        {
            writer.Clear();
            ids.Clear();
            hourFrom = -1;
            foreach (var g in progs.Values) { g.Id = 0; g.ClearHour(); }
            foreach (var p in procs.Values) if (p.Parent != null) p.Parent.Id = 0;   // 이미 끝난 부모는 progs에 없다
            if (started && !paused) Begin(env.Now());
        }
    }
}

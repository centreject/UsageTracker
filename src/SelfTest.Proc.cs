using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace UsageTracker
{
    // 자체 시험: 프로세스 기록 (ProcMonitor·ProcWriter·ProcFiles·ProcDay·ProcCleaner)
    static partial class SelfTest
    {
        sealed class FakeProcs : IProcSource
        {
            public sealed class P
            {
                public uint Pid, Parent;
                public long Created, Cpu, Ram, Ended;
                public string Path, Name;
                public bool Locked, Window;      // Locked = 열 수 없는 프로세스 (SYSTEM 등)
            }

            readonly FakeEnv env;
            public readonly Dictionary<uint, P> Live = new Dictionary<uint, P>();
            readonly Dictionary<IntPtr, P> held = new Dictionary<IntPtr, P>();
            int lastHandle;
            public int Scans;                    // 모든 프로세스를 읽은 횟수
            public int Held { get { return held.Count; } }
            public long CpuIdle, CpuTotal;
            public readonly List<GpuEngine> Gpu = new List<GpuEngine>();

            public FakeProcs(FakeEnv env) { this.env = env; }

            public void Crash() { held.Clear(); }      // 프로세스가 끝나면 Windows가 핸들을 닫는다

            public P Start(uint pid, string path, uint parent = 0)
            {
                return Live[pid] = new P { Pid = pid, Parent = parent, Path = path, Name = path == null ? "hidden.exe" : ProcFiles.FileName(path), Created = env.Now().ToFileTime(), Ram = 50 << 20 };
            }
            public void End(uint pid) { Live[pid].Ended = env.Now().ToFileTime(); Live.Remove(pid); }
            public void Use(uint pid, double cpuSec) { Live[pid].Cpu += (long)Math.Round(cpuSec * 1e7); }
            public void SetGpu(string key, bool video, double busySec) { Gpu.RemoveAll(e => e.Key == key); Gpu.Add(new GpuEngine { Key = key, Video = video, Busy = (long)(busySec * 1e7) }); }

            static ProcSample Read(P p) { return new ProcSample { Pid = p.Pid, ParentPid = p.Parent, Created = p.Created, Cpu = p.Cpu, Ram = p.Ram, Name = p.Name }; }
            public List<ProcSample> All()
            {
                Scans++;
                var list = new List<ProcSample> { new ProcSample { Name = "" } };   // Idle (번호 0)
                foreach (var p in Live.Values) list.Add(Read(p));
                return list;
            }
            public HashSet<uint> Pids() { var set = new HashSet<uint>(Live.Keys); set.Add(0); return set; }
            public ProcSample Open(uint pid)
            {
                P p;
                if (!Live.TryGetValue(pid, out p) || p.Locked || p.Path == null) return null;
                var s = Read(p);
                s.Name = null; s.Path = p.Path;
                held[s.Handle = (IntPtr)(++lastHandle)] = p;
                return s;
            }
            public bool Ended(IntPtr h, out long end, out long cpu) { end = held[h].Ended; cpu = held[h].Cpu; return end != 0; }
            public void Close(IntPtr h) { if (!held.Remove(h)) throw new InvalidOperationException("핸들을 두 번 닫음"); }
            public string PathOf(uint pid) { P p; return Live.TryGetValue(pid, out p) ? p.Path : null; }
            public HashSet<uint> WindowPids() { var set = new HashSet<uint>(); foreach (var p in Live.Values) if (p.Window) set.Add(p.Pid); return set; }
            public PcSample Pc() { return new PcSample { CpuIdle = CpuIdle, CpuTotal = CpuTotal, Gpu = new List<GpuEngine>(Gpu) }; }
            public void ForgetGpu() { }
        }

        static Tracker NewProcTracker(FakeEnv env, FakeProcs procs, string dir)
        {
            var t = NewTracker(env, dir);
            t.UseProcMonitor(new ProcMonitor(env, procs, dir));
            return t;
        }

        /// <summary>실제처럼 10초마다 프로세스 확인, 60초마다 주기 작업, 300초마다 저장하며 until까지 보낸다. each는 10초마다 부른다.</summary>
        static void RunTo(FakeEnv env, Tracker t, double until, Action each = null)
        {
            for (double next = Math.Floor(env.T / 10) * 10 + 10; next <= until; next += 10)
            {
                env.T = next;
                if (each != null) each();
                t.CheckProcesses();
                if (next % 60 == 0) t.Tick();
                if (next % 300 == 0) t.Flush();
            }
            env.T = until;
        }

        static ProcDay ProcLoad(string dir, DateTime day) { return ProcDay.Load(dir, day, day.Date.AddDays(3), false, 5, ProcFiles.DeletedIds(dir)); }

        static int ProcId(string dir, string path)
        {
            foreach (var g in ProcFiles.LoadList(dir)) if (!g.Deleted && g.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) return g.Id;
            return -1;
        }

        static ProcDayProgram ProcOf(string dir, DateTime day, string path)
        {
            ProcDayProgram p;
            var d = ProcLoad(dir, day);
            return d != null && d.Programs.TryGetValue(ProcId(dir, path), out p) ? p : new ProcDayProgram();
        }

        /// <summary>1분 기록 줄을 "분:CPU%/RAM/창"으로 이어 쓴 것.</summary>
        static string MinuteRows(ProcDayProgram p)
        {
            return string.Join(" ", p.Minutes.ConvertAll(m => m.At + ":" + ProcFormat.Num(m.Cpu) + "/" + m.Ram + "/" + (m.Window ? 1 : 0)).ToArray());
        }

        static void Same(string what, string expected, string actual) { True(what + ": 기대 \"" + expected + "\", 실제 \"" + actual + "\"", expected == actual); }

        static void T78_ProcMinutes()
        {
            var env = NewEnv(0, 0); string dir = NewDir();
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\busy.exe"); procs.Start(101, @"C:\a\busy.exe"); procs.Start(200, @"C:\b\quiet.exe");
            procs.Start(300, @"C:\w\win.exe").Window = true;
            var t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 50); env.LastInputT = 50;
            procs.Use(100, 3); procs.Use(101, 3); procs.Use(200, 0.3);
            RunTo(env, t, 60);      // 1분: 방금 입력이 있었다 → 1% 이상만
            procs.Use(200, 0.3); procs.Use(100, 0.03);
            RunTo(env, t, 120);     // 2분: 입력한 지 1분이 넘었다 → 0.1% 이상
            procs.Live[300].Window = false;
            RunTo(env, t, 180);     // 3분: 창이 닫힘
            t.Shutdown();
            Same("같은 경로는 합쳐 1%부터 적고, 0.05%는 적지 않음", "1:10/100/0", MinuteRows(ProcOf(dir, env.Base, @"C:\a\busy.exe")));
            Same("입력한 지 1분이 지나면 0.1%부터", "2:0.5/50/0", MinuteRows(ProcOf(dir, env.Base, @"C:\b\quiet.exe")));
            Same("창 유무가 바뀐 분은 쓴 CPU가 없어도 적음", "1:0/50/1 3:0/50/0", MinuteRows(ProcOf(dir, env.Base, @"C:\w\win.exe")));
            string text = File.ReadAllText(ProcFormat.DayFile(dir, env.Base));
            True("1분 기록 줄 형식", text.StartsWith("V\t1\r\nB\t0000\r\n") && text.Contains("\r\nM\t0001\t" + ProcId(dir, @"C:\a\busy.exe") + "\t10\t100\t0\t\r\n"));
        }

        static void T79_ProcRuns()
        {
            var env = NewEnv(); string dir = NewDir();
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\launcher.exe");
            var t = NewProcTracker(env, procs, dir);
            DateTime day = env.Base.Date;
            env.T = 12; procs.Start(400, @"C:\x\child.exe", 100); procs.Use(400, 1.5);
            env.T = 14; procs.End(100);                 // 부모가 자식보다 먼저 끝나도, 같은 확인에서 부모를 알 수 있다
            env.T = 20; t.CheckProcesses();
            env.T = 25.4; procs.Use(400, 2); procs.End(400);
            env.T = 30; t.CheckProcesses();
            var child = ProcSaved(t, dir, day, @"C:\x\child.exe").Runs;
            True("자식 프로세스 한 번", child.Count == 1);
            Near("시작 시각은 실제 시작한 때", 12, (child[0].Start - env.Base).TotalSeconds);
            Near("끝난 시각은 확인한 때가 아니라 실제로 끝난 때", 25, (child[0].End.Value - env.Base).TotalSeconds, 0.9);
            Near("쓴 CPU 전체", 3.5, child[0].CpuSec, 0.01);
            True("부모", child[0].Parent == ProcId(dir, @"C:\a\launcher.exe"));
            True("핸들을 모두 닫음", procs.Held == 0);

            int scans = procs.Scans;
            env.T = 35; procs.Start(500, @"C:\Windows\svc.exe").Locked = true;
            env.T = 40; t.CheckProcesses();
            True("열 수 없는 새 프로세스가 있을 때만 전체를 읽음", procs.Scans == scans + 1);
            env.T = 43; procs.End(500);
            env.T = 50; t.CheckProcesses();
            var svc = ProcSaved(t, dir, day, @"C:\Windows\svc.exe").Runs;
            True("열 수 없는 프로세스도 시작·끝을 적음", svc.Count == 1 && svc[0].End != null && double.IsNaN(svc[0].CpuSec));
            Near("끝난 시각은 사라진 것을 본 때", 50, (svc[0].End.Value - env.Base).TotalSeconds);

            env.T = 51; procs.Start(600, @"C:\x\one.exe"); t.CheckProcesses();
            env.T = 55; procs.End(600); procs.Start(600, @"C:\x\two.exe", 700);
            env.T = 57; procs.Start(700, @"C:\x\late.exe");     // 자식보다 늦게 시작한 같은 번호는 부모가 아니다
            env.T = 60; t.CheckProcesses(); t.Tick();
            True("같은 번호를 다시 받은 프로세스를 1분 확인에서 구분", ProcSaved(t, dir, day, @"C:\x\one.exe").Runs[0].End != null && ProcSaved(t, dir, day, @"C:\x\two.exe").Runs.Count == 1);
            True("자식보다 늦게 시작한 것은 부모로 적지 않음", ProcSaved(t, dir, day, @"C:\x\two.exe").Runs[0].Parent == ProcFormat.ParentUnknown);

            env.T = 61; procs.Start(800, @"C:\x\minute.exe"); procs.Use(800, 1);
            env.T = 120; t.Tick(); env.T = 121.5; procs.Use(800, 1.5); procs.End(800); env.T = 130; t.CheckProcesses();      // 10초 확인보다 1분 기록이 먼저 본 프로세스
            var byMinute = ProcSaved(t, dir, day, @"C:\x\minute.exe").Runs[0];
            Near("1분 기록에서 처음 본 프로세스도 끝난 시각이 정확함", 121, (byMinute.End.Value - env.Base).TotalSeconds, 0.9);
            Near("쓴 CPU도", 2.5, byMinute.CpuSec, 0.01);

            for (uint i = 0; i < 50; i++) procs.Start(1000 + i, @"C:\b\cc.exe", 700);
            env.T = 140; t.CheckProcesses();
            True("짧은 프로세스가 몰려도 잡아 두는 핸들은 " + ProcMonitor.MaxHandles + "개까지 (" + procs.Held + ")", procs.Held == ProcMonitor.MaxHandles);
            for (uint i = 0; i < 50; i += 2) procs.End(1000 + i);
            RunTo(env, t, 300);
            True("1분 기록을 두 번 지나면 핸들을 놓음", procs.Held == 0);
            True("묶음 실행 50번", ProcSaved(t, dir, day, @"C:\b\cc.exe").Runs.Count == 50);
            procs.Start(2000, null, 4).Name = "Registry"; procs.Start(4, null).Name = "System"; procs.Start(2001, null, 700).Name = "svchost.exe";
            env.T = 310; t.CheckProcesses(); t.Shutdown();
            var names = ProcFiles.LoadList(dir).ConvertAll(g => g.Name + "|" + g.Path);
            True("커널 프로세스는 하나로 묶고, 경로 없는 다른 것은 이름으로 따로", names.Contains(ProcFormat.KernelName + "|" + ProcFormat.KernelPath) && names.Contains("svchost.exe|") && !names.Contains("Registry|"));
            True("남은 핸들 없음", procs.Held == 0);

            // 켤 때 다른 프로그램이 목록 파일을 잡고 있으면, 풀린 뒤에 이어서 시작한다 (번호를 다시 쓰지 않게 목록을 읽기 전에는 적지 않는다)
            string list = Path.Combine(dir, ProcFormat.ListFile);
            int last = ProcFiles.LoadList(dir).Count;
            procs.Start(3000, @"C:\x\after.exe");
            using (new FileStream(list, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                t = NewProcTracker(env, procs, dir);
                env.T = 320; t.CheckProcesses();
            }
            env.T = 330; t.CheckProcesses(); t.Shutdown();
            True("목록을 읽은 뒤 시작하고 번호를 이어서 씀", ProcId(dir, @"C:\x\after.exe") == last + 1);
        }

        /// <summary>지금까지의 기록을 저장하고 그 프로그램의 하루를 읽는다.</summary>
        static ProcDayProgram ProcSaved(Tracker t, string dir, DateTime day, string path) { t.Flush(); return ProcOf(dir, day, path); }

        static void T80_ProcMidnightAndRestart()
        {
            var env = NewEnv(23, 50); string dir = NewDir();
            DateTime day1 = env.Base.Date, day2 = day1.AddDays(1);
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\long.exe").Window = true;
            env.T = 60; procs.Start(200, @"C:\a\child.exe", 100);
            var t = NewProcTracker(env, procs, dir);
            env.T = 120; procs.End(100);
            RunTo(env, t, 1500, () => { procs.Use(200, 0.5); });       // 00:15까지 (자정은 600초)
            t.Flush();
            var run = ProcOf(dir, day2, @"C:\a\child.exe").Runs;
            True("자정이 지난 파일에도 다시 적힘", run.Count == 1);
            Near("시작은 어제의 실제 시각", -540, (run[0].Start - day2).TotalSeconds);
            True("끝난 부모도 앞서 알던 대로", run[0].Parent == ProcId(dir, @"C:\a\long.exe"));
            True("자정 전에 끝난 프로그램은 다시 적히지 않음", ProcOf(dir, day2, @"C:\a\long.exe").Runs.Count == 0);

            // 기록 프로그램이 갑자기 꺼진 사이에 200이 끝나고, 20분에 다시 시작
            env.T = 1620; procs.End(200);
            env.T = 1800; procs.Start(300, @"C:\a\child.exe").Window = true;
            t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 3000);
            procs.Live[300].Window = false;
            RunTo(env, t, 3600);
            t.Flush();
            var d = ProcLoad(dir, day2); var p = d.Programs[ProcId(dir, @"C:\a\child.exe")];
            True("두 번 돈 것으로 읽힘", p.Runs.Count == 2);
            True("기록하지 않는 동안 끝난 것은 걸린 시간을 모름", p.Runs[0].End == null && !d.StillRunning(p.Runs[0]) && d.StillRunning(p.Runs[1]));
            var on = d.Running(p); var win = d.Windowed(p, on);
            True("꺼진 동안은 돌고 있던 것으로 치지 않음", on[10] && !on[18] && on[25]);
            True("다시 시작하면 창 유무를 처음부터", !win[10] && !win[18] && win[25] && win[39] && !win[41] && !win[49]);
        }

        static void T81_ProcPauseSleep()
        {
            var env = NewEnv(0, 0); string dir = NewDir();
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\app.exe");
            Action work = () => { if (procs.Live.ContainsKey(100)) procs.Use(100, 1); procs.CpuTotal += 120 * 10000000L; procs.CpuIdle += 90 * 10000000L; };   // 10초마다 1초 = 10%, PC 전체는 25%
            var t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 300, work);
            t.SetPause(-1);
            env.T = 305; procs.Start(200, @"C:\a\secret.exe", 100); procs.Use(200, 50);
            RunTo(env, t, 600, work);
            env.T = 602; procs.End(200);
            env.T = 604; t.SetPause(0);
            RunTo(env, t, 900, work);
            t.SetSuspended(true);
            env.T = 9000; procs.Use(100, 500); t.SetSuspended(false);      // 2시간 넘게 잠
            RunTo(env, t, 9300, work);
            env.T = 12000; procs.Use(100, 500);                          // 절전 알림 없이 잠
            RunTo(env, t, 12300, work);
            t.Shutdown();
            var d = ProcLoad(dir, env.Base);
            True("일시정지하는 동안 뜬 프로그램은 목록에도 없음", ProcId(dir, @"C:\a\secret.exe") == -1);
            var rows = d.Programs[ProcId(dir, @"C:\a\app.exe")].Minutes;
            True("일시정지한 5–10분에는 프로그램 줄이 없음", !rows.Exists(m => m.At > 5 && m.At <= 10));
            True("PC 전체 줄은 일시정지 표시와 함께 남음", d.Totals[8] != null && d.Totals[8].Paused && !d.Totals[3].Paused && !d.Totals[13].Paused);
            double worst = 0; foreach (var m in rows) worst = Math.Max(worst, Math.Abs(m.Cpu - 10));
            True("멈추거나 잔 동안 쓴 CPU가 한꺼번에 적히지 않음 (10%에서 가장 먼 값 " + worst.ToString("0.#") + ")", worst < 2.5);
            True("잔 시간에는 PC 전체 줄이 없고, 깨어난 첫 1분도 적지 않음", d.Totals[60] == null && d.Totals[151] == null && d.Totals[152] != null && d.Totals[200] == null && d.Totals[201] == null && d.Totals[202] != null);
            Near("PC 전체 CPU는 모든 코어 기준", 25, d.Totals[3].Cpu, 0.1);
            Near("잔 뒤에도 잔 시간으로 나누지 않음", 25, d.Totals[152].Cpu, 0.1);
        }

        static void T82_ProcHours()
        {
            var env = NewEnv(9, 0); string dir = NewDir();
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\tiny.exe"); procs.Start(200, @"C:\a\win.exe").Window = true; procs.Start(300, @"C:\a\idle.exe");
            Action work = () => { env.LastInputT = env.T; procs.Use(100, 0.01); procs.Use(200, 1); };      // tiny는 0.1%: 입력 중에는 1분 기록에 남지 않는다
            var t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 1800, work); procs.Live[200].Window = false;
            RunTo(env, t, 3600 + 1200, work);      // 10시 20분
            t.Shutdown();                          // 정상 종료: 10시의 20분까지 요약
            env.T += 60;
            t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 3600 + 2400, work); t.Flush();        // 10시 40분에 갑자기 꺼짐
            env.T += 60;
            t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 7200 + 120, work); t.Shutdown();
            var d = ProcLoad(dir, env.Base);
            var tiny = d.Programs[ProcId(dir, @"C:\a\tiny.exe")]; var win = d.Programs[ProcId(dir, @"C:\a\win.exe")];
            True("적게 쓴 프로그램은 1분 기록에 없어도", tiny.Minutes.Count == 0);
            Near("1시간 요약에는 쓴 만큼 남음", 3.5, tiny.Hours[9].Cpu, 0.1);
            Near("돌고 있던 분", 59, tiny.Hours[9].Minutes, 1);
            Near("창이 없던 동안의 CPU", 180, win.Hours[9].Back, 7);
            Near("창이 있던 분", 30, win.Hours[9].WindowMinutes, 1);
            Near("메모리 평균", 50, win.Hours[9].RamAvg, 0.1);
            // 10시: 0–20분 요약 + 21–40분은 요약 없이 꺼짐(1분 기록으로 채움) + 41–59분 요약
            Near("요약이 둘로 나뉘고 가운데가 빠진 시간도 합치면 온전함", 57 * 6, win.Hours[10].Cpu, 15);
            Near("돌고 있던 분도", 57, win.Hours[10].Minutes, 3);
            True("CPU를 하나도 쓰지 않은 프로그램은 요약에 없음", d.Programs[ProcId(dir, @"C:\a\idle.exe")].Hours[9] == null);
        }

        static void T83_ProcTotals()
        {
            var env = NewEnv(0, 0); string dir = NewDir();
            var procs = new FakeProcs(env);
            procs.SetGpu("a/0", false, 0); procs.SetGpu("b/0", false, 0); procs.SetGpu("a/6", true, 0);
            var t = NewProcTracker(env, procs, dir);
            procs.SetGpu("a/0", false, 18); procs.SetGpu("b/0", false, 18); procs.SetGpu("a/6", true, 23.1);
            procs.CpuTotal = 720 * 10000000L; procs.CpuIdle = 540 * 10000000L;
            RunTo(env, t, 60);
            procs.SetGpu("a/0", false, 1); procs.SetGpu("b/0", false, 24); procs.SetGpu("c/0", false, 9999);      // a의 드라이버가 다시 시작됨, c는 새로 찾음
            RunTo(env, t, 120);
            procs.Gpu.Clear();
            RunTo(env, t, 180); t.Shutdown();
            var d = ProcLoad(dir, env.Base);
            Near("CPU", 25, d.Totals[1].Cpu, 0.01);
            Near("GPU는 더하지 않고 가장 바쁜 엔진", 30, d.Totals[1].Gpu, 0.01);
            Near("영상 엔진은 따로", 38.5, d.Totals[1].Video, 0.01);
            Near("누적값이 줄거나 새로 찾은 엔진은 그 1분에 세지 않음", 10, d.Totals[2].Gpu, 0.01);
            True("읽지 못하면 0이 아니라 빈칸", double.IsNaN(d.Totals[3].Gpu) && double.IsNaN(d.Totals[3].Video));
            Near("마지막 입력 뒤 지난 초", 120, d.Totals[2].IdleSec);
        }

        static void T84_ProcExclude()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Paths["game.exe"] = @"C:\g\game.exe"; env.Paths["python.exe:bot.py"] = @"C:\py\python.exe";
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\g\game.exe"); procs.Start(200, @"C:\temp\game.exe"); procs.Start(300, @"C:\py\python.exe"); procs.Start(400, @"C:\g\helper.exe", 100);
            var t = NewTracker(env, dir);
            t.SetExcluded(new[] { "game.exe", "python.exe:bot.py" });
            t.UseProcMonitor(new ProcMonitor(env, procs, dir));
            RunTo(env, t, 300, () => { foreach (var p in procs.Live.Keys) procs.Use(p, 1); });
            t.Flush();
            DateTime day = env.Base.Date;
            True("제외한 앱은 목록에도 없음", ProcId(dir, @"C:\g\game.exe") == -1);
            True("이름만 같은 다른 폴더의 프로그램은 적음", ProcOf(dir, day, @"C:\temp\game.exe").Minutes.Count > 0);
            True("실행기는 제외하지 않음", ProcOf(dir, day, @"C:\py\python.exe").Minutes.Count > 0);
            True("부모가 제외한 앱이면 이름 대신 표시만", ProcOf(dir, day, @"C:\g\helper.exe").Runs[0].Parent == ProcFormat.ParentExcluded);

            env.Paths["helper.exe"] = @"C:\g\helper.exe";
            t.SetExcluded(new[] { "helper.exe" });       // 제외를 바꾸면 바로 적용
            int before = ProcOf(dir, day, @"C:\g\helper.exe").Minutes.Count;
            RunTo(env, t, 600, () => { foreach (var p in procs.Live.Keys) procs.Use(p, 1); });
            t.Shutdown();
            var d = ProcLoad(dir, day);
            True("새로 제외한 앱은 그때부터 적지 않음", d.Programs[ProcId(dir, @"C:\g\helper.exe")].Minutes.Count == before && !d.StillRunning(d.Programs[ProcId(dir, @"C:\g\helper.exe")].Runs[0]));
            True("제외를 푼 앱은 그때부터 적음", d.Programs[ProcId(dir, @"C:\g\game.exe")].Minutes.TrueForAll(m => m.At > 605) && d.Programs[ProcId(dir, @"C:\g\game.exe")].Runs.Count == 1);
        }

        static void T85_ProcDelete()
        {
            var env = NewEnv(23, 0); string dir = NewDir();
            DateTime day1 = env.Base.Date, day2 = day1.AddDays(1);
            env.Paths["bad.exe"] = @"C:\a\bad.exe";
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\bad.exe"); procs.Start(200, @"C:\a\kid.exe", 100); procs.Start(300, @"C:\b\bad.exe");
            Action work = () => { foreach (var p in procs.Live.Keys) procs.Use(p, 1); };
            var t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 7200, work);         // 다음 날 01시
            t.Flush();
            int old = ProcId(dir, @"C:\a\bad.exe"), same = ProcId(dir, @"C:\b\bad.exe");
            File.WriteAllText(Path.Combine(dir, ProcFormat.SigFile), "V\t1\r\nC:\\a\\bad.exe\tx\r\nC:\\b\\bad.exe\ty\r\n");
            t.DeleteApps(new[] { "bad.exe" });
            True("이름과 경로는 바로 지움", ProcId(dir, @"C:\a\bad.exe") == -1 && !File.ReadAllText(Path.Combine(dir, ProcFormat.ListFile)).Contains(@"C:\a\bad.exe"));
            True("이름만 같은 다른 폴더의 프로그램은 남음", ProcId(dir, @"C:\b\bad.exe") == same && ProcOf(dir, day2, @"C:\b\bad.exe").Minutes.Count > 0);
            True("서명 정보도 그 경로만 지움", File.ReadAllText(Path.Combine(dir, ProcFormat.SigFile)) == "V\t1\r\nC:\\b\\bad.exe\ty\r\n");
            Func<DateTime, string, bool> has = (day, tag) => Array.Exists(File.ReadAllLines(tag == "H" ? ProcFormat.SumFile(dir, day) : ProcFormat.DayFile(dir, day)), l => l.StartsWith(tag + "\t") && l.Split('\t')[2] == old.ToString());
            True("지금 쓰는 파일의 줄은 바로 지움", !has(day2, "M") && !has(day2, "S") && !has(day2, "H"));
            True("지난 파일의 줄은 아직 있지만 읽히지 않음", has(day1, "M") && !ProcLoad(dir, day1).Programs.ContainsKey(old) && ProcFiles.PurgePending(dir));
            True("부모였던 줄은 지운 앱으로", ProcOf(dir, day1, @"C:\a\kid.exe").Runs[0].Parent == ProcFormat.ParentDeleted && ProcOf(dir, day2, @"C:\a\kid.exe").Runs[0].Parent == ProcFormat.ParentDeleted);
            RunTo(env, t, 7500, work); t.Flush();
            int again = ProcId(dir, @"C:\a\bad.exe");
            True("돌고 있으면 새 번호로 다시 적음", again > old && again > same && ProcOf(dir, day2, @"C:\a\bad.exe").Minutes.TrueForAll(m => m.At >= 60));
            ProcCleaner.Run(dir, env.Now());
            True("정리 프로세스가 지난 파일에서도 지움", !has(day1, "M") && !has(day1, "S") && !ProcFiles.PurgePending(dir));
            True("지난 파일의 다른 줄은 그대로", ProcOf(dir, day1, @"C:\b\bad.exe").Minutes.Count > 50 && ProcOf(dir, day1, @"C:\a\kid.exe").Runs[0].Parent == ProcFormat.ParentDeleted);

            t.ResetAll();
            True("전체 초기화는 지난 파일까지 모두 지움", Directory.GetFiles(dir, ProcFormat.AllFiles).Length == 0);
            RunTo(env, t, 7800, work); t.Shutdown();
            var list = ProcFiles.LoadList(dir);
            True("초기화한 뒤 돌고 있던 프로그램은 처음부터 있던 것으로, 번호는 이어서", list.Count == 3 && list.TrueForAll(g => g.First && g.Id > again));
            True("초기화 뒤의 기록만 남음", ProcLoad(dir, day1) == null && ProcOf(dir, day2, @"C:\a\kid.exe").Minutes.TrueForAll(m => m.At >= 65));
        }

        static void T86_ProcClean()
        {
            var env = NewEnv(20, 0); string dir = NewDir();
            DateTime day1 = env.Base.Date, day2 = day1.AddDays(1);
            var procs = new FakeProcs(env);
            procs.Start(100, @"C:\a\miner.exe"); procs.Start(200, @"C:\a\front.exe").Window = true;
            bool active = true;
            Action work = () =>
            {
                if (active) env.LastInputT = env.T;
                procs.Use(200, 0.5); if (env.IdleMs() > 120000) procs.Use(100, 4);      // 입력이 멈추고 2분 뒤부터 일하는 프로그램
                procs.CpuTotal += 120 * 10000000L; procs.CpuIdle += (env.IdleMs() > 120000 ? 60 : 108) * 10000000L;
            };
            var t = NewProcTracker(env, procs, dir);
            RunTo(env, t, 3600, work);                      // 20–21시: 사용
            active = false; RunTo(env, t, 7200, work);      // 21–22시: 자리 비움
            active = true; env.LastInputT = env.T; t.IdlePoll(); RunTo(env, t, 9000, work);
            env.Audio.Add("a.exe");                         // 22시 30분부터 음악을 켜 두고 자리를 뜸: 사용 기록은 사용 중
            active = false; RunTo(env, t, 10800, work);
            env.Audio.Clear(); active = true; env.LastInputT = env.T; RunTo(env, t, 14400 + 1200, work);      // 0시 20분
            t.Flush();

            var d = ProcLoad(dir, day1);
            True("자리 비움은 마지막 입력 때부터", !d.IsAway(1259) && d.Away[1262] && d.Away[1315] && !d.IsAway(1325));
            True("소리 때문에 사용 중인 동안은 입력 없음으로, 마지막 입력까지 되감음", !d.Away[1360] && d.NoInput[1352] && d.NoInput[1375] && !d.NoInput[1345] && !d.IsAway(1385));
            var miner = d.Programs[ProcId(dir, @"C:\a\miner.exe")];
            Near("자리 비움 중에 쓴 CPU", 58 * 24, miner.Hours[21].Away, 60);
            Near("음악을 켜 둔 동안도", 28 * 24, miner.Hours[22].Away, 60);
            Near("돌고 있던 분", 59, miner.Hours[21].AwayMinutes, 2);

            string idle = ProcFormat.IdleFile(dir, day1);
            ProcCleaner.Run(dir, day2.AddMinutes(3));
            True("자정 직후에는 어제를 아직 쓰는 중으로 봄", !File.Exists(idle));
            ProcCleaner.Run(dir, env.Now());
            string first = File.ReadAllText(idle);
            True("끝난 날만 계산함", ProcIdle.DoneDays(dir, day1).SetEquals(new[] { day1 }));
            True("자리 비움 중 CPU 줄", first.Contains("\r\nA\t1021\t" + ProcId(dir, @"C:\a\miner.exe") + "\t" + ProcFormat.Num2(miner.Hours[21].Away) + "\t"));
            True("실행 횟수 줄 (부모를 모르면 빈칸)", first.Contains("\r\nR\t10\t" + ProcId(dir, @"C:\a\front.exe") + "\t\t1\r\n"));
            var pc = ProcIdle.PcHour(d, 21);
            Near("PC 전체의 자리 비움 중 평균", 50, pc.AwayCpu, 2); True("PC 전체 줄", first.Contains("\r\nT\t1021\t"));
            ProcCleaner.Run(dir, env.Now());
            True("이미 계산한 날은 다시 적지 않음", File.ReadAllText(idle) == first);

            // 통계 창의 일·주·월 보기: 끝난 날(계산해 둔 값)과 오늘(1분 기록)을 합친다
            int mid = ProcId(dir, @"C:\a\miner.exe");
            Func<Ui.Period, DateTime, DateTime, Ui.ProcReport> report = (p, from, to) => Ui.ProcReport.Load(dir, p, from, to, env.Now(), false, 5);
            var day = report(Ui.Period.Day, day1, day2); var week = report(Ui.Period.Week, day1.AddDays(-1), day1.AddDays(6)); var month = report(Ui.Period.Month, new DateTime(2026, 3, 1), new DateTime(2026, 4, 1));
            int cores = Environment.ProcessorCount;
            Near("일 보기: PC 전체 기준의 자리 비움 중 CPU", (miner.Hours[21].Away + miner.Hours[22].Away + miner.Hours[23].Away) / cores, day.Programs[mid].Total.Away, 0.1);
            True("일 보기에는 1분 기록과 실행 기록이 있음", day.Day != null && day.Programs[mid].Day.Runs.Count == 1 && day.Pc[21].Minutes == 60);
            Near("주 보기는 날과 시간마다", day.Programs[mid].Slots[21].Away, week.Programs[mid].Slots[24 + 21].Away, 0.02);
            Near("월 보기는 날마다", day.Programs[mid].Total.Cpu, month.Programs[mid].Slots[9].Cpu, 0.1);
            Near("오늘은 1분 기록에서", report(Ui.Period.Day, day2, day2.AddDays(1)).Programs[ProcId(dir, @"C:\a\front.exe")].Total.Cpu, week.Programs[ProcId(dir, @"C:\a\front.exe")].Slots[48].Cpu, 0.02);
            Near("PC 전체: 주 보기", day.Pc[21].AwayCpu, week.Pc[24 + 21].AwayCpu, 0.1);
            Near("PC 전체: 월 보기는 그날 자리 비움 중 평균", 48, month.Pc[9].AwayCpu, 2);
            True("주 보기의 실행 기록은 부모마다 횟수와 마지막 날", week.Programs[mid].Starts.Count == 1 && week.Programs[mid].Starts[0].Count == 1 && week.Programs[mid].Starts[0].Last == day1);
            True("그래프 눈금 끝", Ui.ProcChart.NiceTop(38) == 50 && Ui.ProcChart.NiceTop(0.3) == 0.5 && Ui.ProcChart.NiceTop(100) == 100 && Ui.ProcChart.NiceTime(70) == 120 && Ui.ProcChart.NiceTime(90000) == 108000 && Ui.ProcChart.NiceRam(3900) == 5 * 1024);
            File.Move(ProcFormat.DayFile(dir, day1), ProcFormat.DayFile(dir, day1) + ".x");
            var old = report(Ui.Period.Day, day1, day2);
            True("1분 기록이 지워진 날도 1시간 요약은 보임", old.Day == null && old.Programs[mid].Day == null && Math.Abs(old.Programs[mid].Total.Away - day.Programs[mid].Total.Away) < 0.1 && old.Pc[21].Minutes == 60);
            File.Move(ProcFormat.DayFile(dir, day1) + ".x", ProcFormat.DayFile(dir, day1));

            var settings = new Settings(dir) { ProcKeepMonths = 1 }; settings.Save();
            ProcCleaner.Run(dir, day1.AddDays(25));
            True("보관 기간 안의 기록은 남고 밀린 날도 계산함", File.Exists(ProcFormat.DayFile(dir, day1)) && ProcIdle.DoneDays(dir, day1).Count == 2);
            string broken = ProcFormat.DayFile(dir, day1.AddDays(-1));
            File.WriteAllText(broken, "V\t1\r\n");
            ProcCleaner.Run(dir, day1.AddMonths(1).AddDays(1).AddHours(12));
            True("보관 기간이 지난 하루 파일만 지움", !File.Exists(ProcFormat.DayFile(dir, day1)) && File.Exists(ProcFormat.DayFile(dir, day2)) && !File.Exists(broken));
            True("1시간 요약과 자리 비움 값은 계속 남음", File.Exists(ProcFormat.SumFile(dir, day1)) && File.ReadAllText(idle).Contains("\r\nA\t1021\t"));
            settings.ProcKeepMonths = 0; settings.Save();
            ProcCleaner.Run(dir, day1.AddYears(20));
            True("영구로 고르면 지우지 않음", File.Exists(ProcFormat.DayFile(dir, day2)));
            t.Shutdown();
        }

        /// <summary>
        /// 프로세스가 뜨고 끝나고 CPU를 쓰는 것, 일시정지·절전·갑자기 꺼짐·기록 제외·앱 기록 삭제·저장을 섞어 몇 시간을 보낸 뒤, 읽은 기록을 실제로 일어난 일과 맞춰 본다.
        /// </summary>
        static void T88_ProcRandom()
        {
            ProcRandomRange("1-20");
        }

        static void ProcRandomRange(string range)
        {
            var bad = new List<string>();
            foreach (int seed in Seeds(range)) ProcRandom(seed, bad);
            True("어긋난 기록 " + bad.Count + "건: " + string.Join(" / ", bad.ToArray()), bad.Count == 0);
        }

        sealed class Truth { public string Path; public double Start, End = double.NaN, Cpu, Recent; public uint Pid; }      // Recent = 마지막 1분 기록 뒤로 쓴 CPU

        static void ProcRandom(int seed, List<string> bad)
        {
            var rnd = new Random(seed);
            var env = new FakeEnv { Base = new DateTime(2026, 3, 31, 20, rnd.Next(60), rnd.Next(60)) };      // 자정과 월말을 넘긴다
            string dir = NewDir();
            string[] paths = { @"C:\a\one.exe", @"C:\a\two.exe", @"C:\b\one.exe", @"C:\c\three.exe" };
            env.Paths["two.exe"] = paths[1]; env.Paths["three.exe"] = paths[3];
            var procs = new FakeProcs(env);
            var truth = new List<Truth>();
            var live = new Dictionary<uint, Truth>();
            uint next = 10;
            var t = NewProcTracker(env, procs, dir);
            bool paused = false, excluded = false, calm = seed % 3 == 0;      // calm: 일시정지·절전 등이 없어 쓴 CPU가 빠짐없이 남아야 한다
            double check = 10, tick = 60, flush = 300, ev = 3, end = 5 * 3600, seen = 0;
            Action<double> sleep = sec => { env.T += sec; end += sec; check = env.T + rnd.Next(1, 10); tick = env.T + rnd.Next(1, 60); flush = env.T + rnd.Next(1, 300); };
            Func<uint> any = () => new List<uint>(live.Keys)[rnd.Next(live.Count)];
            while (env.T < end)
            {
                env.T = Math.Min(Math.Min(check, tick), Math.Min(flush, ev));
                if (env.T >= check) { t.CheckProcesses(); check += 10; if (!paused) seen = env.T; }
                if (env.T >= tick) { t.Tick(); tick += 60; foreach (var x in live.Values) x.Recent = 0; }
                if (env.T >= flush) { t.Flush(); flush += 300; }
                if (env.T < ev) continue;
                int k = rnd.Next(1000);
                if (calm && k >= 940) k = 973 + k % 20;
                if (k < 300)
                {
                    uint pid = rnd.Next(4) == 0 && next > 12 ? (uint)(10 + rnd.Next((int)(next - 10))) : next++;       // 가끔 끝난 번호를 다시 쓴다
                    if (!live.ContainsKey(pid))
                    {
                        string path = paths[rnd.Next(4)];
                        procs.Start(pid, path, live.Count > 0 ? any() : 0).Locked = rnd.Next(5) == 0;
                        truth.Add(live[pid] = new Truth { Path = path, Start = env.T, Pid = pid });
                    }
                }
                else if (k < 570) { if (live.Count > 0) { uint pid = any(); live[pid].End = env.T; procs.End(pid); live.Remove(pid); } }
                else if (k < 940) { if (live.Count > 0) { uint pid = any(); double sec = rnd.NextDouble() * 2; procs.Use(pid, sec); live[pid].Cpu += sec; live[pid].Recent += sec; } }
                else if (k < 950) { paused = !paused; t.SetPause(paused ? -1 : 0); if (!paused) seen = env.T; }
                else if (k < 955) { t.SetSuspended(true); sleep(rnd.Next(60, 5000)); t.SetSuspended(false); }
                else if (k < 960) sleep(rnd.Next(300, 5000));                  // 절전 알림 없이 잠
                else if (k < 965) { procs.Crash(); env.T += rnd.Next(1, 300); t = NewProcTracker(env, procs, dir); paused = false; sleep(0); }      // 갑자기 꺼졌다 다시 시작
                else if (k < 970) { excluded = !excluded; t.SetExcluded(excluded ? new[] { "two.exe" } : new string[0]); }
                else if (k < 973) t.DeleteApps(new[] { "three.exe" });
                else if (k < 985) { env.LastInputT = env.T; foreach (var p in procs.Live.Values) p.Window = rnd.Next(2) == 0; }
                else env.LastInputT = env.T;
                ev = env.T + 0.5 + rnd.NextDouble() * 9;
            }
            t.Shutdown();
            Action<string> no = what => bad.Add("시드 " + seed + " " + what);
            if (procs.Held != 0) no("닫지 않은 핸들 " + procs.Held);
            ProcCleaner.Run(dir, env.Now());

            var names = new Dictionary<int, string>();
            foreach (var g in ProcFiles.LoadList(dir)) if (!g.Deleted) { if (names.ContainsValue(g.Path)) no("목록에 두 번: " + g.Path); names[g.Id] = g.Path; }
            var counted = new Dictionary<string, double>();
            foreach (var day in ProcFormat.Days(dir))
            {
                var d = ProcLoad(dir, day);
                foreach (var kv in d.Programs)
                {
                    string path;
                    if (!names.TryGetValue(kv.Key, out path)) { no("목록에 없는 번호 " + kv.Key); continue; }
                    foreach (var r in kv.Value.Runs)
                    {
                        double start = (r.Start - env.Base).TotalSeconds;
                        string which = ProcFiles.FileName(path) + " " + r.Pid + " " + (int)start + "초 ";
                        var real = truth.Find(x => x.Pid == r.Pid && x.Path == path && Math.Abs(x.Start - start) < 1.5);
                        if (real == null) { no(which + "없던 프로세스"); continue; }
                        double ended = r.End == null ? double.NaN : (r.End.Value - env.Base).TotalSeconds;
                        if (r.End != null && !(ended >= real.End - 1.5)) no(which + "실제보다 일찍 끝남");
                        if (!double.IsNaN(r.CpuSec) && Math.Abs(r.CpuSec - real.Cpu) > 0.02) no(which + "쓴 CPU가 다름");
                        if (day == env.Now().Date && !paused && d.StillRunning(r) && real.End < seen - 0.1) no(which + "끝난 프로세스를 돌고 있다고 읽음");
                    }
                    double sum;
                    counted.TryGetValue(path, out sum);
                    for (int i = 0; i < 24; i++)
                    {
                        var h = kv.Value.Hours[i];
                        if (h == null) continue;
                        sum += h.Cpu;
                        // 1분 기록은 0.1% 단위라 한 줄에 0.03초까지 어긋난다. 요약을 나눠 적은 바로 그 분에 갑자기 꺼지면 그 1분은 어느 쪽에도 들지 않을 수 있다
                        double oneMinute = 0;
                        foreach (var m in kv.Value.Minutes) if (m.At / 60 == i) oneMinute = Math.Max(oneMinute, m.Cpu * 0.6);
                        if (h.Away > h.Cpu + 2 + oneMinute || h.Back > h.Cpu + 0.1 || h.AwayBack > h.Away + 0.1 || h.WindowMinutes > h.Minutes)
                            no(ProcFiles.FileName(path) + " " + day.Day + "일 " + i + "시 일부가 전체보다 큼 (CPU " + h.Cpu.ToString("0.0") + " 창 없음 " + h.Back.ToString("0.0") + " 자리 비움 " + h.Away.ToString("0.0") + "/" + h.AwayBack.ToString("0.0") + " 분 " + h.Minutes + "/" + h.WindowMinutes + ")");
                    }
                    counted[path] = sum;
                    for (int i = 1; i < kv.Value.Minutes.Count; i++) if (kv.Value.Minutes[i].At < kv.Value.Minutes[i - 1].At) { no("1분 기록이 거꾸로"); break; }
                }
            }
            foreach (var kv in counted)
            {
                double total = 0, missed = 0;      // 핸들을 놓은 뒤 끝난 프로세스는 마지막 1분 기록 뒤로 쓴 것을 알 수 없다
                foreach (var x in truth) if (x.Path == kv.Key) { total += x.Cpu; missed += x.Recent; }
                if (kv.Value > total + 1) no("실제보다 많이 씀: " + kv.Key + " " + kv.Value.ToString("0.0") + " > " + total.ToString("0.0"));
                if (calm && kv.Value < total - missed - 1) no("쓴 CPU가 빠짐: " + kv.Key + " " + kv.Value.ToString("0.0") + " < " + total.ToString("0.0") + " - " + missed.ToString("0.0"));
            }
        }

        static void T89_ProcView()
        {
            string dir = NewDir(), exe = Path.Combine(dir, "a.exe");
            string system = Path.Combine(Environment.SystemDirectory, "ntdll.dll"), notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            var store = new Ui.SignatureStore(dir);
            var s = store.Get(system);
            True("파일 안에 서명이 있는 Windows 파일: " + s.Text, s.State == Ui.SignatureInfo.Kind.Valid && s.Signer.StartsWith("Microsoft"));
            if (File.Exists(notepad)) True("카탈로그로 서명된 파일: " + store.Get(notepad).Text, store.Get(notepad).State == Ui.SignatureInfo.Kind.Valid && store.Get(notepad).Signer.StartsWith("Microsoft"));
            File.Copy(System.Reflection.Assembly.GetExecutingAssembly().Location, exe);
            True("서명하지 않은 파일: " + store.Get(exe).Text, store.Get(exe).State == Ui.SignatureInfo.Kind.None);
            var bytes = File.ReadAllBytes(system);
            bytes[bytes.Length / 3] ^= 0x55;
            File.WriteAllBytes(exe, bytes);
            File.SetLastWriteTimeUtc(exe, DateTime.UtcNow.AddMinutes(1));
            True("파일이 바뀌면 다시 확인하고, 서명한 뒤 고친 파일은 올바르지 않음: " + store.Get(exe).Text, store.Get(exe).State == Ui.SignatureInfo.Kind.Invalid);
            True("없는 파일", store.Get(Path.Combine(dir, "none.exe")).State == Ui.SignatureInfo.Kind.NoFile);
            string saved = File.ReadAllText(Path.Combine(dir, ProcFormat.SigFile));
            True("결과를 적어 둠", saved.Contains(system + "\t") && saved.Contains(exe + "\t"));
            var again = new Ui.SignatureStore(dir);
            File.WriteAllText(Path.Combine(dir, ProcFormat.SigFile), saved.Replace("\t1\tMicrosoft", "\t1\tStored"));
            True("적어 둔 결과를 씀: " + again.Get(system).Text, again.Get(system).Signer.StartsWith("Stored"));

            Same("CPU 시간 표기", "– / 0.1초 미만 / 0.4초 / 9.9초 / 10초 / 2분 5초 / 1시간 1분", string.Join(" / ", Array.ConvertAll(new[] { 0, 0.03, 0.4, 9.94, 9.96, 125, 3661 }, v => Ui.ProcessView.CpuTime(v))));
            Same("비율 표기", "– / 0.0% / 0.1% 미만 / 0.1% / 100.0%", string.Join(" / ", Array.ConvertAll(new[] { double.NaN, 0, 0.04, 0.05, 100 }, v => Ui.ProcessView.Percent(v))));
            Same("메모리 표기", "1 MB 미만 / 999 MB / 1.0 GB / 3.9 GB", string.Join(" / ", Array.ConvertAll(new[] { 0.5, 999, 1000, 4000.0 }, v => Ui.ProcessView.Ram(v))));
            var live = Ui.ProcLive.Read();
            True("지금 돌고 있는 프로그램에 이 프로그램이 있음", live.ContainsKey(Process.GetCurrentProcess().MainModule.FileName));
            True("커널 프로세스는 하나로", live.ContainsKey(ProcFormat.KernelPath) && !live.ContainsKey("?System") && !live.ContainsKey("?Registry"));
        }

        static void T87_ProcRealSource()
        {
            var env = new RealEnv(new AppResolver(new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase)));
            var source = new RealProcSource(env.AppWindowPids);
            var me = Process.GetCurrentProcess();
            uint pid = (uint)me.Id;
            var all = source.All();
            var self = all.Find(s => s.Pid == pid);
            True("모든 프로세스에 이 프로세스가 있음 (" + all.Count + "개)", self != null && all.Count > 10);
            Near("시작 시각", 0, (DateTime.FromFileTime(self.Created) - me.StartTime).TotalSeconds, 0.1);
            me.Refresh();
            Near("CPU 시간", me.TotalProcessorTime.TotalSeconds, self.Cpu / 1e7, 1);
            True("메모리는 전체 작업 집합보다 작음", self.Ram > 1 << 20 && self.Ram <= me.WorkingSet64 + (20 << 20));
            True("이름", self.Name.Equals(Path.GetFileName(me.MainModule.FileName), StringComparison.OrdinalIgnoreCase));
            True("번호 목록", source.Pids().Contains(pid) && !source.Pids().Contains(3));
            var open = source.Open(pid);
            True("하나만 열어도 시작·부모가 같음", open.Created == self.Created && open.ParentPid == self.ParentPid && open.Handle != IntPtr.Zero);
            long end, cpu;
            True("아직 끝나지 않음", !source.Ended(open.Handle, out end, out cpu) && cpu >= open.Cpu);
            source.Close(open.Handle);
            Same("경로", me.MainModule.FileName.ToLowerInvariant(), (source.PathOf(pid) ?? "").ToLowerInvariant());
            int none = 0, odd = 0;
            foreach (var s in all)
            {
                if (s.Pid == 0) continue;
                string path = source.PathOf(s.Pid);
                if (path == null) none++;
                else if (path.IndexOf('\\') < 0 || path.IndexOf("\\Device\\", StringComparison.OrdinalIgnoreCase) == 0) odd++;
            }
            True("경로를 못 읽는 것은 커널 프로세스 몇 개뿐 (" + none + "개), 드라이브 경로가 아닌 것 " + odd + "개", none < 15 && odd < 5);
            var a = source.Pc(); System.Threading.Thread.Sleep(50); var b = source.Pc();
            True("PC 전체 CPU 누적값이 늘어남", b.CpuTotal > a.CpuTotal && b.CpuIdle >= a.CpuIdle && b.CpuTotal - a.CpuTotal >= b.CpuIdle - a.CpuIdle);
            True("GPU 엔진 누적값은 줄지 않음 (" + b.Gpu.Count + "개)", a.Gpu.Count == b.Gpu.Count && b.Gpu.TrueForAll(e => e.Busy >= a.Gpu.Find(x => x.Key == e.Key).Busy));
            source.WindowPids();
        }
    }
}

// Phase-0 measurement prototype for the process monitor (not part of the app).
// Every 5 s: one NtQuerySystemInformation process snapshot (simulates 5/10/60-second sampling to count short-lived processes).
// Every 60 s: per-process CPU from cumulative times, GPU per process via PDH "GPU Engine" counters, row-count projections.
// Writes summary.txt next to the exe every 10 minutes. Read-only; writes nothing else.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Proto
{
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);
    [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);

    sealed class Pr
    {
        public string Name, Parent; public long Create, Cpu, MinuteCpu; public int LastK, Ppid;
        public bool Seen10, Seen60; public long Ws, PeakWs, Priv;
    }

    static IntPtr buf; static int bufLen = 1 << 20, lastRet;
    static readonly Dictionary<int, Pr> procs = new Dictionary<int, Pr>();
    static int k;
    // short-lived
    static long exited, missed60, missed10;
    static readonly Dictionary<string, int> shortNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    // per-minute counts
    static long minutes, idleMinutes;
    static readonly double[] thresholds = { 0.0, 0.1, 0.5, 1.0, 5.0 };   // % of one core over the minute (0.0 = any CPU)
    static readonly long[] cpuRows = new long[5];
    static long gpuAny, gpuOver1, gpuMinutesOk;
    // hourly
    static readonly HashSet<string> hourAny = new HashSet<string>(), hourOver1 = new HashSet<string>(), hourGpu = new HashSet<string>();
    static long hours, hourRowsAny, hourRowsOver1, hourRowsGpu;
    // idle view (what the feature would show)
    static readonly Dictionary<string, double> idleCpuSec = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, double> idleGpuMin = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    // cost
    static double snapMsSum, snapMsMax, pdhMsSum, pdhMsMax; static long snaps, pdhCalls;
    static string memBeforePdh = "?", memAfterPdh = "?", pdhState = "not started";
    static IntPtr pdhQuery, pdhCounter;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static string outDir, summaryName = "summary.txt";
    static long gaps; static double gapSeconds; static bool stallTest;

    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("psapi.dll")] static extern bool EnumProcesses([Out] uint[] ids, int size, out int needed);

    static void Bench()
    {
        int ret; int n = 200; var sw = new Stopwatch();
        Snapshot(); Snapshot();   // warm up JIT
        sw.Restart(); for (int i = 0; i < n; i++) NtQuerySystemInformation(5, buf, bufLen, out ret); double nt = sw.Elapsed.TotalMilliseconds / n;
        sw.Restart(); for (int i = 0; i < n; i++) { k++; Snapshot(); } double full = sw.Elapsed.TotalMilliseconds / n;
        sw.Restart(); for (int i = 0; i < n; i++) CloseHandle(CreateToolhelp32Snapshot(2, 0)); double th = sw.Elapsed.TotalMilliseconds / n;
        var ids = new uint[4096]; int need;
        sw.Restart(); for (int i = 0; i < n; i++) EnumProcesses(ids, ids.Length * 4, out need); double ep = sw.Elapsed.TotalMilliseconds / n;
        var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
        sw.Restart(); for (int i = 0; i < n; i++) NtQuerySystemInformation(5, buf, bufLen, out ret);
        double cpuNt = (Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalMilliseconds / n;
        File.WriteAllText(Path.Combine(outDir, "bench.txt"), string.Format(
            "per call (ms): NtQuerySystemInformation {0:N2} (CPU {1:N2}), full snapshot+parse {2:N2}, Toolhelp32 snapshot {3:N2}, EnumProcesses {4:N2}; processes {5}, buffer {6:N0} KB\r\n",
            nt, cpuNt, full, th, ep, procs.Count, lastRet / 1024.0));
    }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "bench")
        {
            outDir = Path.GetDirectoryName(typeof(Proto).Assembly.Location);
            buf = Marshal.AllocHGlobal(bufLen);
            Bench();
            return 0;
        }
        double maxHours = args.Length > 0 ? double.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 12;
        outDir = args.Length > 1 ? args[1] : Path.GetDirectoryName(typeof(Proto).Assembly.Location);
        Directory.CreateDirectory(outDir);
        summaryName = "summary-" + DateTime.Now.ToString("MMdd-HHmm") + ".txt";   // a separate file per run, so two runs never overwrite each other
        stallTest = args.Length > 2 && args[2] == "stalltest";
        if (stallTest) summaryName = "stalltest.txt";
        buf = Marshal.AllocHGlobal(bufLen);
        Trim();
        Snapshot();   // k = 0: existing processes count as seen everywhere
        memBeforePdh = Mem();
        InitPdh();
        Trim();
        memAfterPdh = Mem();
        long nextTick = 5000;
        // run time counts awake time only: Stopwatch keeps going during sleep, and the gaps are measured below
        while (clock.Elapsed.TotalSeconds - gapSeconds < maxHours * 3600)
        {
            long wait = nextTick - clock.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);
            else if (wait < -15000)
            {
                // Fell behind by more than a few ticks (sleep/hibernate or a long stall): do not run the missed ticks
                // back to back - that would add "minutes" with nothing measured. Resume from now and count the gap.
                gaps++; gapSeconds += -wait / 1000.0;
                nextTick = clock.ElapsedMilliseconds;
            }
            nextTick += 5000;
            if (stallTest && k == 3) Thread.Sleep(30000);   // trial only: simulate a 30 s stall
            k++;
            Snapshot();
            if (k % 12 == 0) Minute();
            if (k % 720 == 0) Hour();
            if (k % 120 == 0) WriteSummary();
        }
        WriteSummary();
        return 0;
    }

    static void Trim() { GC.Collect(); EmptyWorkingSet(GetCurrentProcess()); }

    static string Mem()
    {
        var p = Process.GetCurrentProcess();
        return string.Format("ws {0:N1} MB, private {1:N1} MB", p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0);
    }

    static void Snapshot()
    {
        var sw = Stopwatch.StartNew();
        int ret;
        int st;
        while ((st = NtQuerySystemInformation(5 /*SystemProcessInformation*/, buf, bufLen, out ret)) == unchecked((int)0xC0000004))
        {
            Marshal.FreeHGlobal(buf); bufLen = Math.Max(bufLen * 2, ret + 65536); buf = Marshal.AllocHGlobal(bufLen);
        }
        if (st != 0) return;
        lastRet = ret;
        int off = 0;
        List<Pr> fresh = null;
        while (true)
        {
            IntPtr e = buf + off;
            int pid = (int)Marshal.ReadInt64(e, 0x50);
            if (pid != 0)
            {
                long create = Marshal.ReadInt64(e, 0x20);
                long cpu = Marshal.ReadInt64(e, 0x28) + Marshal.ReadInt64(e, 0x30);
                Pr p;
                if (!procs.TryGetValue(pid, out p) || p.Create != create)
                {
                    if (p != null) Finish(p);
                    int len = Marshal.ReadInt16(e, 0x38) & 0xFFFF;
                    IntPtr namePtr = Marshal.ReadIntPtr(e, 0x40);
                    p = new Pr { Name = namePtr == IntPtr.Zero ? "?" : Marshal.PtrToStringUni(namePtr, len / 2), Create = create, MinuteCpu = cpu };
                    p.Ppid = (int)Marshal.ReadInt64(e, 0x58);   // parent name resolved after the pass: a child can come before its parent
                    procs[pid] = p;
                    (fresh ?? (fresh = new List<Pr>())).Add(p);
                }
                p.Cpu = cpu; p.LastK = k;
                if (k % 2 == 0) p.Seen10 = true;
                if (k % 12 == 0) p.Seen60 = true;
                p.PeakWs = Marshal.ReadInt64(e, 0x88); p.Ws = Marshal.ReadInt64(e, 0x90); p.Priv = Marshal.ReadInt64(e, 0xC8);
            }
            int next = Marshal.ReadInt32(e, 0);
            if (next == 0) break;
            off += next;
        }
        if (fresh != null)
            foreach (var q in fresh) { Pr parent; q.Parent = procs.TryGetValue(q.Ppid, out parent) && parent.Create <= q.Create ? parent.Name : "?"; }
        List<int> gone = null;
        foreach (var kv in procs) if (kv.Value.LastK != k) (gone ?? (gone = new List<int>())).Add(kv.Key);
        if (gone != null) foreach (var pid in gone) { Finish(procs[pid]); procs.Remove(pid); }
        double ms = sw.Elapsed.TotalMilliseconds;
        snaps++; snapMsSum += ms; if (ms > snapMsMax) snapMsMax = ms;
    }

    // Processes started by the Claude session's shell tools (this conversation), counted apart so they don't skew the picture
    static readonly HashSet<string> toolParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "claude.exe", "bash.exe", "sh.exe", "git.exe", "git-remote-https.exe" };
    static readonly HashSet<string> toolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "git.exe", "bash.exe", "sh.exe", "grep.exe", "head.exe", "tail.exe", "sed.exe", "cat.exe", "wc.exe", "awk.exe", "sort.exe", "cut.exe", "ls.exe", "tr.exe", "git-remote-https.exe", "uname.exe", "date.exe", "du.exe" };
    static long exitedTool, missed60Tool, missed10Tool;
    static bool IsTool(Pr p) { return toolNames.Contains(p.Name) || toolParents.Contains(p.Parent ?? ""); }

    static void Finish(Pr p)
    {
        exited++;
        bool tool = IsTool(p);
        if (tool) exitedTool++;
        if (!p.Seen60)
        {
            missed60++;
            if (tool) missed60Tool++;
            else { int c; shortNames.TryGetValue(p.Name + "  <- " + p.Parent, out c); shortNames[p.Name + "  <- " + p.Parent] = c + 1; }
        }
        if (!p.Seen10) { missed10++; if (tool) missed10Tool++; }
    }

    // per executable name (stand-in for per path: the plan records by path, so many processes of one app become one row)
    static readonly long[] nameRows = new long[5];
    static long gpuNameAny, gpuNameOver1;
    static readonly HashSet<string> hourAnyName = new HashSet<string>(StringComparer.OrdinalIgnoreCase), hourOver1Name = new HashSet<string>(StringComparer.OrdinalIgnoreCase), hourGpuName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static long hourRowsAnyName, hourRowsOver1Name, hourRowsGpuName;

    static bool Idle()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        if (!GetLastInputInfo(ref li)) return false;
        return unchecked((uint)Environment.TickCount - li.dwTime) > 5 * 60 * 1000;
    }

    static void Minute()
    {
        minutes++;
        bool idle = Idle();
        if (idle) idleMinutes++;
        var byName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in procs)
        {
            var p = kv.Value;
            long d = p.Cpu - p.MinuteCpu;
            if (d > 0) { long s; byName.TryGetValue(p.Name, out s); byName[p.Name] = s + d; }
        }
        foreach (var kv in byName)
        {
            double pct = kv.Value / 6e6;
            for (int i = 0; i < thresholds.Length; i++)
                if (i == 0 || pct >= thresholds[i]) nameRows[i]++;
            hourAnyName.Add(kv.Key);
            if (pct >= 1.0) hourOver1Name.Add(kv.Key);
        }
        foreach (var kv in procs)
        {
            var p = kv.Value;
            long delta = p.Cpu - p.MinuteCpu;
            p.MinuteCpu = p.Cpu;
            double pct = delta / 6e6;   // 100ns units over 60 s -> % of one core
            for (int i = 0; i < thresholds.Length; i++)
                if (i == 0 ? delta > 0 : pct >= thresholds[i]) cpuRows[i]++;
            string key = kv.Key + ":" + p.Create;
            if (delta > 0) hourAny.Add(key);
            if (pct >= 1.0) hourOver1.Add(key);
            if (idle && pct >= 1.0) { double v; idleCpuSec.TryGetValue(p.Name, out v); idleCpuSec[p.Name] = v + delta / 1e7; }
        }
        Gpu(idle);
        Trim();
    }

    static void Hour()
    {
        hours++;
        hourRowsAny += hourAny.Count; hourRowsOver1 += hourOver1.Count; hourRowsGpu += hourGpu.Count;
        hourAny.Clear(); hourOver1.Clear(); hourGpu.Clear();
        hourRowsAnyName += hourAnyName.Count; hourRowsOver1Name += hourOver1Name.Count; hourRowsGpuName += hourGpuName.Count;
        hourAnyName.Clear(); hourOver1Name.Clear(); hourGpuName.Clear();
    }

    static void InitPdh()
    {
        uint r = PdhOpenQuery(null, IntPtr.Zero, out pdhQuery);
        if (r != 0) { pdhState = "PdhOpenQuery 0x" + r.ToString("X"); return; }
        r = PdhAddEnglishCounter(pdhQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out pdhCounter);
        if (r != 0) { pdhState = "PdhAddEnglishCounter 0x" + r.ToString("X"); pdhQuery = IntPtr.Zero; return; }
        PdhCollectQueryData(pdhQuery);
        pdhState = "ok";
    }

    static void Gpu(bool idle)
    {
        if (pdhQuery == IntPtr.Zero) return;
        var sw = Stopwatch.StartNew();
        if (PdhCollectQueryData(pdhQuery) != 0) return;
        uint size = 0, count;
        uint r = PdhGetFormattedCounterArray(pdhCounter, 0x200 /*DOUBLE*/, ref size, out count, IntPtr.Zero);
        if (r != 0x800007D2 /*MORE_DATA*/ || size == 0) { pdhState = "array 0x" + r.ToString("X"); return; }
        IntPtr arr = Marshal.AllocHGlobal((int)size);
        var perPid = new Dictionary<int, double>();
        try
        {
            r = PdhGetFormattedCounterArray(pdhCounter, 0x200, ref size, out count, arr);
            if (r != 0) { pdhState = "array2 0x" + r.ToString("X"); return; }
            for (int i = 0; i < count; i++)
            {
                IntPtr item = arr + i * 24;
                uint status = (uint)Marshal.ReadInt32(item, 8);
                if (status > 1) continue;
                double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item, 0));
                if (name == null || !name.StartsWith("pid_")) continue;
                int us = name.IndexOf('_', 4);
                int pid; if (us < 0 || !int.TryParse(name.Substring(4, us - 4), out pid)) continue;
                double cur; perPid.TryGetValue(pid, out cur); perPid[pid] = cur + v;
            }
        }
        finally { Marshal.FreeHGlobal(arr); }
        gpuMinutesOk++;
        var gpuByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in perPid)
        {
            if (kv.Value <= 0) continue;
            Pr q; string nm = procs.TryGetValue(kv.Key, out q) ? q.Name : "pid " + kv.Key;
            double s; gpuByName.TryGetValue(nm, out s); gpuByName[nm] = s + kv.Value;
        }
        foreach (var kv in gpuByName) { gpuNameAny++; if (kv.Value >= 1.0) gpuNameOver1++; hourGpuName.Add(kv.Key); }
        foreach (var kv in perPid)
        {
            if (kv.Value <= 0) continue;
            gpuAny++;
            if (kv.Value >= 1.0) gpuOver1++;
            Pr p; string n = procs.TryGetValue(kv.Key, out p) ? p.Name : "pid " + kv.Key;
            hourGpu.Add(kv.Key + ":" + (p != null ? p.Create : 0));
            if (idle && kv.Value >= 1.0) { double v; idleGpuMin.TryGetValue(n, out v); idleGpuMin[n] = v + kv.Value / 100.0; }
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        pdhCalls++; pdhMsSum += ms; if (ms > pdhMsMax) pdhMsMax = ms;
    }

    static void WriteSummary()
    {
        var self = Process.GetCurrentProcess();
        double el = clock.Elapsed.TotalSeconds;
        double awake = Math.Max(1, el - gapSeconds);
        double perDay = minutes > 0 ? 1440.0 / minutes : 0;
        var sb = new StringBuilder();
        sb.AppendFormat("started {0}, updated {1}\r\n", (DateTime.Now - clock.Elapsed).ToString("MM-dd HH:mm"), DateTime.Now.ToString("MM-dd HH:mm"));
        sb.AppendFormat("elapsed {0:N2} h (awake {5:N2} h), snapshots {1}, minutes {2} (idle {3}), hours {4}\r\n", el / 3600, snaps, minutes, idleMinutes, hours, awake / 3600);
        sb.AppendFormat("gaps (sleep or stall, ticks skipped): {0}, {1:N1} min in total\r\n", gaps, gapSeconds / 60);
        sb.AppendFormat("processes now {0} (Process.GetProcesses {1}), snapshot buffer used {2:N0} KB\r\n", procs.Count, Process.GetProcesses().Length, lastRet / 1024.0);
        Pr me; procs.TryGetValue(self.Id, out me);
        sb.AppendFormat("self-check: own ws from snapshot {0:N1} MB vs Process {1:N1} MB\r\n", me != null ? me.Ws / 1048576.0 : -1, self.WorkingSet64 / 1048576.0);
        sb.AppendLine();
        sb.AppendLine("== cost of this prototype");
        sb.AppendFormat("CPU total {0:N2} s = {1:N4} % of one core\r\n", self.TotalProcessorTime.TotalSeconds, self.TotalProcessorTime.TotalSeconds / awake * 100);
        sb.AppendFormat("snapshot every 5 s: avg {0:N2} ms, max {1:N2} ms\r\n", snaps > 0 ? snapMsSum / snaps : 0, snapMsMax);
        sb.AppendFormat("GPU (PDH) every 60 s: {0}, avg {1:N1} ms, max {2:N1} ms\r\n", pdhState, pdhCalls > 0 ? pdhMsSum / pdhCalls : 0, pdhMsMax);
        sb.AppendFormat("memory before PDH: {0}\r\nmemory after PDH:  {1}\r\nmemory now:        {2}\r\n", memBeforePdh, memAfterPdh, Mem());
        sb.AppendLine();
        sb.AppendLine("== rows per day if one row per process per minute (projection)");
        string[] labels = { "any CPU > 0", ">= 0.1% of a core", ">= 0.5%", ">= 1%", ">= 5%" };
        for (int i = 0; i < 5; i++)
            sb.AppendFormat("{0,-20} {1,8:N1} rows/min  -> {2,9:N0} rows/day  ~{3,6:N2} MB/day at 60 B/row\r\n", labels[i], minutes > 0 ? (double)cpuRows[i] / minutes : 0, cpuRows[i] * perDay, cpuRows[i] * perDay * 60 / 1048576.0);
        sb.AppendFormat("{0,-20} {1,8:N1} rows/min  -> {2,9:N0} rows/day\r\n", "GPU > 0", gpuMinutesOk > 0 ? (double)gpuAny / gpuMinutesOk : 0, gpuMinutesOk > 0 ? gpuAny * 1440.0 / gpuMinutesOk : 0);
        sb.AppendFormat("{0,-20} {1,8:N1} rows/min  -> {2,9:N0} rows/day\r\n", "GPU >= 1%", gpuMinutesOk > 0 ? (double)gpuOver1 / gpuMinutesOk : 0, gpuMinutesOk > 0 ? gpuOver1 * 1440.0 / gpuMinutesOk : 0);
        sb.AppendLine();
        sb.AppendLine("== same, but one row per executable NAME per minute (the plan records per path)");
        for (int i = 0; i < 5; i++)
            sb.AppendFormat("{0,-20} {1,8:N1} rows/min  -> {2,9:N0} rows/day  ~{3,6:N2} MB/day at 60 B/row\r\n", labels[i], minutes > 0 ? (double)nameRows[i] / minutes : 0, nameRows[i] * perDay, nameRows[i] * perDay * 60 / 1048576.0);
        sb.AppendFormat("{0,-20} {1,8:N1} rows/min;  GPU >= 1%: {2:N1} rows/min\r\n", "GPU > 0", gpuMinutesOk > 0 ? (double)gpuNameAny / gpuMinutesOk : 0, gpuMinutesOk > 0 ? (double)gpuNameOver1 / gpuMinutesOk : 0);
        if (hours > 0)
            sb.AppendFormat("hourly per NAME: any CPU {0:N1}/h -> {1:N0}/day; CPU>=1% {2:N1}/h; GPU>0 {3:N1}/h\r\n", (double)hourRowsAnyName / hours, hourRowsAnyName * 24.0 / hours, (double)hourRowsOver1Name / hours, (double)hourRowsGpuName / hours);
        else sb.AppendFormat("hourly per NAME (first hour not finished) so far: any CPU {0}, >=1% {1}, GPU {2}\r\n", hourAnyName.Count, hourOver1Name.Count, hourGpuName.Count);
        sb.AppendLine();
        sb.AppendLine("== hourly summary rows (one row per process per hour)");
        if (hours > 0)
            sb.AppendFormat("any CPU: {0:N1}/h -> {1:N0}/day; CPU>=1% in some minute: {2:N1}/h; GPU>0: {3:N1}/h\r\n", (double)hourRowsAny / hours, hourRowsAny * 24.0 / hours, (double)hourRowsOver1 / hours, (double)hourRowsGpu / hours);
        else sb.AppendFormat("(first hour not finished) so far: any CPU {0}, >=1% {1}, GPU {2}\r\n", hourAny.Count, hourOver1.Count, hourGpu.Count);
        sb.AppendLine();
        sb.AppendLine("== short-lived processes (seen by the 5 s snapshots)");
        sb.AppendFormat("exited {0}; never caught by 60 s sampling {1}; never caught by 10 s sampling {2}\r\n", exited, missed60, missed10);
        sb.AppendFormat("excluding this Claude session's shell tools: exited {0}; missed by 60 s {1}; missed by 10 s {2}\r\n", exited - exitedTool, missed60 - missed60Tool, missed10 - missed10Tool);
        sb.AppendLine("names below exclude those tools (name  <- parent):");
        foreach (var kv in shortNames.OrderByDescending(x => x.Value).Take(15)) sb.AppendFormat("   {0,-40} {1}\r\n", kv.Key, kv.Value);
        sb.AppendLine();
        sb.AppendLine("== while away (no input > 5 min): processes using >= 1% of a core / GPU");
        foreach (var kv in idleCpuSec.OrderByDescending(x => x.Value).Take(15)) sb.AppendFormat("   CPU {0,-40} {1,8:N1} s\r\n", kv.Key, kv.Value);
        foreach (var kv in idleGpuMin.OrderByDescending(x => x.Value).Take(10)) sb.AppendFormat("   GPU {0,-40} {1,8:N2} busy-min\r\n", kv.Key, kv.Value);
        File.WriteAllText(Path.Combine(outDir, summaryName), sb.ToString(), new UTF8Encoding(true));
    }
}

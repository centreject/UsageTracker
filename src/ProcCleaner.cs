using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace UsageTracker
{
    /// <summary>
    /// 프로세스 기록 정리 (--proc-clean). 기록 모드가 하루 한 번 잠깐 띄운다: 통계 창을 열지 않아도 기록이 끝없이 쌓이지 않고, 기록 모드의 메모리도 늘지 않는다.
    ///   1. 지운 앱의 줄을 지난 파일에서 지운다 (ProcFiles.Delete가 남긴 일)
    ///   2. 끝난 날의 자리 비움 중 값을 계산해 proc-idle에 적는다: 주·월 보기가 한 달 치 1분 기록을 읽지 않게, 보관 기간이 지나 1분 기록을 지워도 남게
    ///   3. 보관 기간이 지난 하루 파일을 지운다 (2가 끝난 날만)
    /// 며칠 꺼져 있었으면 밀린 날을 모두 한다. 도중에 꺼져도 다음에 이어서 한다.
    /// </summary>
    static class ProcCleaner
    {
        /// <summary>자정이 지나도 기록 모드가 어제의 마지막 줄을 저장할 때까지(5분마다)는 어제를 아직 쓰는 중으로 본다.</summary>
        const int SettleMinutes = 6;

        [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr process, uint priority);

        public static int Run(string dir, DateTime now)
        {
            if (!Directory.Exists(dir)) return 0;
            using (var m = new Mutex(false, "Local\\UsageTracker.ProcClean." + Program.Fnv(Program.NormalizeDataDir(dir).ToLowerInvariant())))
            {
                bool got;
                try { got = m.WaitOne(5 * 60 * 1000); }      // 정리하는 동안 앱 기록을 지우면 하나 더 뜬다: 앞의 것이 끝난 뒤 이어서 한다
                catch (AbandonedMutexException) { got = true; }
                if (!got) return 0;
                try
                {
                    DateTime today = now.AddMinutes(-SettleMinutes).Date;
                    Purge(dir, today, now);
                    var done = Summarize(dir, today, now);
                    Expire(dir, today, new Settings(dir).ProcKeepMonths, done);
                    return 0;
                }
                catch (Exception ex) { ErrorLog.Write("proc-clean", ex); return 1; }
                finally { m.ReleaseMutex(); }
            }
        }

        /// <summary>게임 등 다른 일을 방해하지 않게 이 프로세스의 CPU·디스크 우선순위를 낮춘다.</summary>
        public static void LowerPriority() { SetPriorityClass(Native.GetCurrentProcess(), 0x00100000 /*PROCESS_MODE_BACKGROUND_BEGIN*/); }

        static void Purge(string dir, DateTime today, DateTime now)
        {
            if (!ProcFiles.PurgePending(dir)) return;
            string purge = ProcFormat.PurgeList(dir), asked = File.ReadAllText(purge);
            var deleted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in ProcFiles.LoadList(dir)) if (g.Deleted) deleted.Add(g.Id.ToString());
            deleted.IntersectWith(asked.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            if (deleted.Count > 0)
            {
                var files = new List<string>();
                foreach (var day in ProcFormat.Days(dir)) if (day < today) files.Add(ProcFormat.DayFile(dir, day));
                string current = ProcFormat.SumFile(dir, today);
                foreach (var f in Directory.GetFiles(dir, ProcFormat.SumPrefix + "*.tsv")) if (!f.Equals(current, StringComparison.OrdinalIgnoreCase)) files.Add(f);
                files.AddRange(Directory.GetFiles(dir, ProcFormat.IdlePrefix + "*.tsv"));
                foreach (var f in files)
                    ProcFiles.Locked(dir, () => { if (File.Exists(f)) AtomicFile.RewriteLines(f, line => ProcFiles.WithoutIds(line, deleted)); });
            }
            if (today != now.Date) return;   // 어제 파일을 건너뛰었다: 다음에 마저 한다
            ProcFiles.Locked(dir, () => { if (File.Exists(purge) && File.ReadAllText(purge) == asked) File.Delete(purge); });   // 그사이 더 지운 앱이 있으면 남겨 둔다
        }

        /// <summary>아직 계산하지 않은 끝난 날을 계산해 적는다. 계산이 끝난 날들을 돌려준다.</summary>
        static HashSet<DateTime> Summarize(string dir, DateTime today, DateTime now)
        {
            var done = new HashSet<DateTime>();
            var byMonth = new SortedDictionary<DateTime, List<DateTime>>();
            foreach (var day in ProcFormat.Days(dir))
            {
                if (day >= today) continue;
                var month = new DateTime(day.Year, day.Month, 1);
                List<DateTime> days;
                if (!byMonth.TryGetValue(month, out days)) { byMonth[month] = days = new List<DateTime>(); done.UnionWith(ProcIdle.DoneDays(dir, month)); }
                if (!done.Contains(day)) days.Add(day);
            }
            int idleMinutes = new Settings(dir).IdleMinutes;
            foreach (var kv in byMonth)
            {
                if (kv.Value.Count == 0) continue;
                var deleted = ProcFiles.DeletedIds(dir);
                var sb = new StringBuilder();
                foreach (var day in kv.Value)
                {
                    var d = ProcDay.Load(dir, day, now, false, idleMinutes, deleted);
                    if (d != null) ProcIdle.Write(sb, d);
                }
                ProcFiles.Locked(dir, () =>
                {
                    if (!File.Exists(ProcFormat.DayFile(dir, kv.Value[0]))) return;   // 그사이 전체 초기화를 했다
                    string f = ProcFormat.IdleFile(dir, kv.Key);
                    var text = new StringBuilder();
                    if (!File.Exists(f)) text.Append(SessionFormat.VersionTag).Append('\t').Append(SessionFormat.Version).Append("\r\n");
                    else foreach (var line in AtomicFile.ReadLinesShared(f)) text.Append(line).Append("\r\n");
                    AtomicFile.WriteAllText(f, text.Append(sb).ToString());
                    done.UnionWith(kv.Value);
                });
            }
            return done;
        }

        static void Expire(string dir, DateTime today, int keepMonths, HashSet<DateTime> done)
        {
            if (keepMonths == 0) return;
            DateTime limit = today.AddMonths(-keepMonths);
            foreach (var day in ProcFormat.Days(dir))
                if (day < limit && done.Contains(day)) ProcFiles.Locked(dir, () => File.Delete(ProcFormat.DayFile(dir, day)));
        }
    }

    /// <summary>한 시간 동안의 PC 전체 평균. 읽은 값이 없으면 NaN.</summary>
    sealed class ProcPcHour
    {
        public double Cpu, Gpu, Video, AwayCpu, AwayGpu, AwayVideo;
        public int Minutes, AwayMinutes;
    }

    /// <summary>자리 비움 중의 값 (proc-idle-YYYY-MM.tsv). 정리 프로세스가 쓰고 통계 창의 주·월 보기가 읽는다.</summary>
    static class ProcIdle
    {
        /// <summary>하루 치를 줄로 적는다. 끝났다는 줄(D)은 맨 뒤.</summary>
        public static void Write(StringBuilder sb, ProcDay d)
        {
            string dd = ProcFormat.Hour(d.Day).Substring(0, 2);
            var ids = new List<int>(d.Programs.Keys);
            ids.Sort();
            foreach (int id in ids)
            {
                var p = d.Programs[id];
                for (int h = 0; h < 24; h++)
                {
                    var u = p.Hours[h];
                    if (u == null || u.Away <= 0) continue;
                    Line(sb, "A", dd + h.ToString("00"), id.ToString(), ProcFormat.Num2(u.Away), ProcFormat.Num2(u.AwayBack), u.AwayMinutes.ToString());
                }
                var runs = new SortedDictionary<int, int>();
                foreach (var r in p.Runs) { int n; if (r.Start.Date == d.Day) { runs.TryGetValue(r.Parent, out n); runs[r.Parent] = n + 1; } }
                foreach (var kv in runs) Line(sb, "R", dd, id.ToString(), ProcFormat.Parent(kv.Key), kv.Value.ToString());
            }
            for (int h = 0; h < 24; h++)
            {
                var t = PcHour(d, h);
                if (t.Minutes == 0) continue;
                Line(sb, "T", dd + h.ToString("00"), ProcFormat.Num(t.Cpu), ProcFormat.Num(t.Gpu), ProcFormat.Num(t.Video), t.Minutes.ToString(),
                    ProcFormat.Num(t.AwayCpu), ProcFormat.Num(t.AwayGpu), ProcFormat.Num(t.AwayVideo), t.AwayMinutes.ToString());
            }
            Line(sb, "D", dd);
        }

        static void Line(StringBuilder sb, params string[] cells) { sb.Append(string.Join("\t", cells)).Append("\r\n"); }

        /// <summary>1분 줄로 한 시간의 평균을 낸다.</summary>
        public static ProcPcHour PcHour(ProcDay d, int hour)
        {
            var t = new ProcPcHour();
            var all = new Average[6];
            for (int m = hour * 60; m < hour * 60 + 60; m++)
            {
                var v = d.Totals[m];
                if (v == null) continue;
                bool away = d.IsAway(m);
                t.Minutes++;
                if (away) t.AwayMinutes++;
                all[0].Add(v.Cpu); all[1].Add(v.Gpu); all[2].Add(v.Video);
                if (away) { all[3].Add(v.Cpu); all[4].Add(v.Gpu); all[5].Add(v.Video); }
            }
            t.Cpu = all[0].Value; t.Gpu = all[1].Value; t.Video = all[2].Value;
            t.AwayCpu = all[3].Value; t.AwayGpu = all[4].Value; t.AwayVideo = all[5].Value;
            return t;
        }

        struct Average
        {
            double sum; int n;
            public void Add(double v) { if (!double.IsNaN(v)) { sum += v; n++; } }
            public double Value { get { return n == 0 ? double.NaN : sum / n; } }
        }

        /// <summary>그달에 계산이 끝난 날들.</summary>
        public static HashSet<DateTime> DoneDays(string dir, DateTime month)
        {
            var set = new HashSet<DateTime>();
            string f = ProcFormat.IdleFile(dir, month);
            if (!File.Exists(f)) return set;
            foreach (var line in AtomicFile.ReadLinesShared(f))
            {
                int d;
                if (line.Length == 4 && line.StartsWith("D\t", StringComparison.Ordinal) && ProcFormat.TryInt(line.Substring(2), out d) && d >= 1 && d <= DateTime.DaysInMonth(month.Year, month.Month))
                    set.Add(new DateTime(month.Year, month.Month, d));
            }
            return set;
        }
    }
}

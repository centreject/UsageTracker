using System;
using System.Collections.Generic;
using System.IO;

namespace UsageTracker.Ui
{
    /// <summary>부모 프로그램 하나가 띄운 횟수와 마지막 날.</summary>
    sealed class ProcStarts { public int Parent, Count; public DateTime Last; }

    /// <summary>보고 있는 기간 동안의 프로그램 하나. CPU는 작업 관리자처럼 PC 전체 기준이다: 모든 코어를 다 쓰면 100%, 그렇게 1시간이면 1시간.</summary>
    sealed class ProcStat
    {
        public ProcProgram Program;
        public readonly ProcUse Total = new ProcUse();
        public ProcUse[] Slots;                     // 그래프의 칸마다 (일: 24시간, 주: 168시간, 월: 날짜). 쓴 것이 없으면 null
        public readonly List<ProcStarts> Starts = new List<ProcStarts>();     // 주·월 보기의 실행 기록
        public ProcDayProgram Day;                  // 일 보기의 1분 기록과 실행 기록 (없으면 null)

        /// <summary>경로가 없는 프로세스인지 (Windows 커널 제외).</summary>
        public bool NoPath { get { return Program.Path.Length == 0; } }
        public bool IsKernel { get { return Program.Path == ProcFormat.KernelPath; } }
    }

    /// <summary>
    /// 프로세스 탭 한 화면의 자료. 끝난 날은 1시간 요약과 정리 프로세스가 계산해 둔 값만 읽고, 아직 계산하지 않은 날(오늘)과 일 보기만 1분 기록을 읽는다.
    /// </summary>
    sealed class ProcReport
    {
        public Period Period;
        public DateTime From, To;
        public ProcDay Day;                         // 일 보기의 1분 기록. 보관 기간이 지났거나 기록이 없으면 null
        public readonly Dictionary<int, ProcStat> Programs = new Dictionary<int, ProcStat>();
        public ProcPcHour[] Pc;                     // 칸마다 PC 전체 평균 (기록이 없으면 Minutes = 0)
        public Dictionary<int, ProcProgram> List = new Dictionary<int, ProcProgram>();       // 지우지 않은 모든 프로그램
        int cores = Math.Max(1, Environment.ProcessorCount);

        public int SlotCount { get { return Period == Period.Day ? 24 : Period == Period.Week ? 7 * 24 : (int)(To - From).TotalDays; } }

        int SlotOf(DateTime hour)
        {
            int day = (int)(hour.Date - From).TotalDays;
            return Period == Period.Day ? hour.Hour : Period == Period.Week ? day * 24 + hour.Hour : day;
        }

        public static ProcReport Load(string dir, Period period, DateTime from, DateTime to, DateTime now, bool recorderAlive, int idleMinutes)
        {
            var r = new ProcReport { Period = period, From = from, To = to };
            var deleted = new HashSet<int>();
            foreach (var g in ProcFiles.LoadList(dir)) if (g.Deleted) deleted.Add(g.Id); else r.List[g.Id] = g;
            r.Pc = new ProcPcHour[r.SlotCount];
            for (int i = 0; i < r.Pc.Length; i++) r.Pc[i] = new ProcPcHour();

            var open = new List<DateTime>();          // 1분 기록에서 계산할 날
            for (var month = new DateTime(from.Year, from.Month, 1); month < to && month <= now; month = month.AddMonths(1))
            {
                var done = ProcIdle.DoneDays(dir, month);
                var ready = new HashSet<DateTime>();
                for (var d = month < from ? from : month; d < to && d.Month == month.Month && d <= now; d = d.AddDays(1))
                {
                    bool minutes = File.Exists(ProcFormat.DayFile(dir, d));
                    if (minutes && (period == Period.Day || !done.Contains(d))) open.Add(d); else ready.Add(d);
                }
                if (ready.Count > 0) { r.AddSums(dir, month, ready); r.AddIdle(dir, month, ready); }
            }
            foreach (var d in open)
            {
                var day = ProcDay.Load(dir, d, now, recorderAlive, idleMinutes, deleted);
                if (day == null) continue;
                r.AddDay(day);
                if (period == Period.Day) r.Day = day;
            }
            return r;
        }

        ProcStat Stat(int id)
        {
            ProcStat s;
            if (Programs.TryGetValue(id, out s)) return s;
            ProcProgram g;
            if (!List.TryGetValue(id, out g)) return null;      // 지운 앱, 또는 목록에 쓰기 전에 꺼진 것
            return Programs[id] = new ProcStat { Program = g, Slots = new ProcUse[SlotCount] };
        }

        void Add(int id, DateTime hour, ProcUse u, int coresThen)
        {
            var s = Stat(id);
            if (s == null) return;
            double k = 1.0 / Math.Max(1, coresThen);
            var pc = new ProcUse
            {
                Cpu = u.Cpu * k, Back = u.Back * k, Away = u.Away * k, AwayBack = u.AwayBack * k, CpuMax = u.CpuMax * k,
                RamSum = u.RamSum, RamCount = u.RamCount, RamMax = u.RamMax, Minutes = u.Minutes, WindowMinutes = u.WindowMinutes, AwayMinutes = u.AwayMinutes
            };
            s.Total.Add(pc);
            int slot = SlotOf(hour);
            (s.Slots[slot] ?? (s.Slots[slot] = new ProcUse())).Add(pc);
        }

        void AddPc(DateTime hour, ProcPcHour t)
        {
            var p = Pc[SlotOf(hour)];
            p.Cpu = Mean(p.Cpu, p.Minutes, t.Cpu, t.Minutes); p.Gpu = Mean(p.Gpu, p.Minutes, t.Gpu, t.Minutes); p.Video = Mean(p.Video, p.Minutes, t.Video, t.Minutes);
            p.AwayCpu = Mean(p.AwayCpu, p.AwayMinutes, t.AwayCpu, t.AwayMinutes); p.AwayGpu = Mean(p.AwayGpu, p.AwayMinutes, t.AwayGpu, t.AwayMinutes);
            p.AwayVideo = Mean(p.AwayVideo, p.AwayMinutes, t.AwayVideo, t.AwayMinutes);
            p.Minutes += t.Minutes; p.AwayMinutes += t.AwayMinutes;
        }

        static double Mean(double a, int na, double b, int nb)
        {
            if (nb == 0 || double.IsNaN(b)) return na == 0 ? double.NaN : a;
            return na == 0 || double.IsNaN(a) ? b : (a * na + b * nb) / (na + nb);
        }

        void AddDay(ProcDay d)
        {
            foreach (var kv in d.Programs)
            {
                var s = Stat(kv.Key);
                if (s == null) continue;
                for (int h = 0; h < 24; h++)
                    if (kv.Value.Hours[h] != null) Add(kv.Key, d.Day.AddHours(h), kv.Value.Hours[h], kv.Value.Hours[h].Cores > 0 ? kv.Value.Hours[h].Cores : cores);
                if (Period == Period.Day) s.Day = kv.Value;
                else foreach (var r in kv.Value.Runs) if (r.Start.Date == d.Day) AddStart(s, r.Parent, 1, d.Day);
            }
            for (int h = 0; h < 24; h++)
            {
                var t = ProcIdle.PcHour(d, h);
                if (t.Minutes > 0) AddPc(d.Day.AddHours(h), t);
            }
        }

        static void AddStart(ProcStat s, int parent, int count, DateTime day)
        {
            var x = s.Starts.Find(p => p.Parent == parent);
            if (x == null) s.Starts.Add(x = new ProcStarts { Parent = parent });
            x.Count += count;
            if (day > x.Last) x.Last = day;
        }

        readonly Dictionary<long, int> coresOf = new Dictionary<long, int>();      // 프로그램과 시간마다 그때의 코어 수 (자리 비움 값에는 코어 수가 없다)
        static long CoreKey(int id, DateTime hour) { return ((long)id << 32) | (uint)(hour.Ticks / TimeSpan.TicksPerHour & 0xFFFFFFFF); }

        void AddSums(string dir, DateTime month, HashSet<DateTime> days)
        {
            string f = ProcFormat.SumFile(dir, month);
            if (!File.Exists(f)) return;
            foreach (var line in AtomicFile.ReadLinesShared(f))
            {
                DateTime hour; int id; ProcUse u;
                if (!ProcDay.TryHourRow(line, month, out hour, out id, out u) || !days.Contains(hour.Date)) continue;
                if (u.Cores > 0) { cores = u.Cores; coresOf[CoreKey(id, hour)] = u.Cores; }
                Add(id, hour, u, cores);
            }
        }

        void AddIdle(string dir, DateTime month, HashSet<DateTime> days)
        {
            string f = ProcFormat.IdleFile(dir, month);
            if (!File.Exists(f)) return;
            foreach (var line in AtomicFile.ReadLinesShared(f))
            {
                var p = line.Split('\t');
                DateTime hour; int id, n;
                if (p[0] == "A" && p.Length >= 6 && ProcFormat.TryHour(p[1], month, out hour) && days.Contains(hour.Date) && ProcFormat.TryInt(p[2], out id))
                {
                    var u = new ProcUse();
                    if (!ProcFormat.TryNum(p[3], out u.Away) || !ProcFormat.TryNum(p[4], out u.AwayBack) || !ProcFormat.TryInt(p[5], out u.AwayMinutes)) continue;
                    int c;
                    Add(id, hour, u, coresOf.TryGetValue(CoreKey(id, hour), out c) ? c : cores);
                }
                else if (p[0] == "R" && p.Length >= 5 && ProcFormat.TryHour(p[1] + "00", month, out hour) && days.Contains(hour.Date) && ProcFormat.TryInt(p[2], out id))
                {
                    int parent;
                    var s = Stat(id);
                    if (s != null && Period != Period.Day && ProcFormat.TryParent(p[3], out parent) && ProcFormat.TryInt(p[4], out n))
                        AddStart(s, parent > 0 && !List.ContainsKey(parent) ? ProcFormat.ParentDeleted : parent, n, hour.Date);
                }
                else if (p[0] == "T" && p.Length >= 10 && ProcFormat.TryHour(p[1], month, out hour) && days.Contains(hour.Date))
                {
                    var t = new ProcPcHour();
                    if (ProcFormat.TryNum(p[2], out t.Cpu) && ProcFormat.TryNum(p[3], out t.Gpu) && ProcFormat.TryNum(p[4], out t.Video) && ProcFormat.TryInt(p[5], out t.Minutes)
                        && ProcFormat.TryNum(p[6], out t.AwayCpu) && ProcFormat.TryNum(p[7], out t.AwayGpu) && ProcFormat.TryNum(p[8], out t.AwayVideo) && ProcFormat.TryInt(p[9], out t.AwayMinutes))
                        AddPc(hour, t);
                }
            }
        }

        /// <summary>실행 기록에 보일 부모 이름.</summary>
        public string ParentName(int parent)
        {
            ProcProgram g;
            if (parent == ProcFormat.ParentExcluded) return "제외한 앱";
            if (parent == ProcFormat.ParentDeleted) return "지운 앱";
            return parent > 0 ? List.TryGetValue(parent, out g) ? g.Name : "지운 앱" : "알 수 없음";
        }
    }
}

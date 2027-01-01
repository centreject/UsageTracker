using System;
using System.Collections.Generic;
using System.IO;

namespace UsageTracker
{
    /// <summary>1분 동안의 프로그램 하나 (M 줄).</summary>
    struct ProcMinute { public int At; public double Cpu; public int Ram; public bool Window; public int Part; }   // At = 그날의 몇 번째 분, Part = 몇 번째 B 줄 뒤인지

    /// <summary>1분 동안의 PC 전체 (T 줄). 읽지 못한 값은 NaN.</summary>
    sealed class ProcTotal { public double Cpu, Gpu, Video; public int IdleSec, Cores; public bool Paused; }

    /// <summary>프로세스가 한 번 돈 것 (S·E 줄).</summary>
    sealed class ProcRun
    {
        public uint Pid;
        public DateTime Start;
        public DateTime? End;              // 모르면 null (아직 돌고 있거나, 기록하지 않는 동안 끝남)
        public int Parent;                 // 번호 또는 ProcFormat.Parent*
        public int Part;                   // 마지막으로 적힌 것이 몇 번째 B 줄 뒤인지
        public double CpuSec = double.NaN;
    }

    /// <summary>한 시간(또는 더 긴 기간) 동안 프로그램 하나가 쓴 양. CPU 시간은 코어 하나 기준(초).</summary>
    sealed class ProcUse
    {
        public double Cpu, Back;           // 쓴 CPU, 그 가운데 창이 없던 동안
        public double Away, AwayBack;      // 자리 비움 중에 쓴 CPU, 그 가운데 창이 없던 동안
        public double CpuMax, RamSum, RamMax;   // CPU%는 1분 평균의 최고
        public int Minutes, WindowMinutes, AwayMinutes, RamCount;
        public int Cores;

        public double RamAvg { get { return RamCount == 0 ? 0 : RamSum / RamCount; } }

        public void Add(ProcUse o)
        {
            Cpu += o.Cpu; Back += o.Back; Away += o.Away; AwayBack += o.AwayBack;
            CpuMax = Math.Max(CpuMax, o.CpuMax); RamMax = Math.Max(RamMax, o.RamMax);
            RamSum += o.RamSum; RamCount += o.RamCount;
            Minutes += o.Minutes; WindowMinutes += o.WindowMinutes; AwayMinutes += o.AwayMinutes;
            if (o.Cores > 0) Cores = o.Cores;
        }
    }

    /// <summary>하루 동안의 프로그램 하나.</summary>
    sealed class ProcDayProgram
    {
        public readonly List<ProcMinute> Minutes = new List<ProcMinute>();
        public readonly List<ProcRun> Runs = new List<ProcRun>();
        public readonly ProcUse[] Hours = new ProcUse[24];   // 기록이 없는 시간은 null

        public ProcUse Hour(int h) { return Hours[h] ?? (Hours[h] = new ProcUse()); }
    }

    /// <summary>
    /// 하루 치 프로세스 기록. 1분 기록에는 기준보다 적게 쓴 시간이 빠지므로 쓴 양은 1시간 요약에서 얻고, 요약이 없는 분(지금 시간, 갑자기 꺼진 때)만 1분 기록으로 채운다.
    /// 자리 비움은 사용 시간 기록(PC 사용 구간)과 맞춰 정한다. 화면 모드와 정리 프로세스가 쓴다.
    /// </summary>
    sealed class ProcDay
    {
        public const int DayMinutes = 24 * 60;

        public DateTime Day;
        public readonly ProcTotal[] Totals = new ProcTotal[DayMinutes];      // 없으면 null (꺼짐·절전)
        /// <summary>사용 기록상 자리 비움·잠금이었던 분.</summary>
        public readonly bool[] Away = new bool[DayMinutes];
        /// <summary>사용 기록상 사용 중이지만(음악·영상) 자리 비움 기준보다 오래 입력이 없던 분.</summary>
        public readonly bool[] NoInput = new bool[DayMinutes];
        public readonly Dictionary<int, ProcDayProgram> Programs = new Dictionary<int, ProcDayProgram>();
        readonly List<int> partStart = new List<int> { 0 }, partLast = new List<int> { -1 };   // B 줄로 나뉜 부분마다 시작한 분과 마지막 T 줄의 분

        /// <summary>그날 파일이 끝날 때까지 돌고 있던 프로세스인지 (끝났다는 줄이 없고, 마지막 B 줄 뒤에도 적혔다).</summary>
        public bool StillRunning(ProcRun r) { return r.End == null && r.Part == partStart.Count - 1; }

        ProcDayProgram Program(int id)
        {
            ProcDayProgram p;
            if (!Programs.TryGetValue(id, out p)) Programs[id] = p = new ProcDayProgram();
            return p;
        }

        /// <summary>그날 기록을 읽는다. 기록이 없는 날이면 null. idleMinutes는 자리 비움 기준(설정).</summary>
        public static ProcDay Load(string dir, DateTime day, DateTime now, bool recorderAlive, int idleMinutes, ICollection<int> deleted)
        {
            string f = ProcFormat.DayFile(dir, day);
            if (!File.Exists(f)) return null;
            var d = new ProcDay { Day = day.Date };
            d.ReadDayFile(f, deleted);
            d.FindAway(UsageReader.Read(dir, d.Day, d.Day.AddDays(1), now, recorderAlive, null, 'U'), idleMinutes);
            d.AddHours(dir, deleted);
            d.AddAway(now);
            return d;
        }

        // ---------- 그날 파일 ----------

        void ReadDayFile(string path, ICollection<int> deleted)
        {
            var runs = new Dictionary<string, ProcRun>(StringComparer.Ordinal);   // 번호|PID|시작: 다시 시작한 때와 자정에 같은 프로세스가 또 적힌다
            foreach (var line in AtomicFile.ReadLinesShared(path))
            {
                if (line.Length < 2 || line[1] != '\t') continue;
                var p = line.Split('\t');
                int at, id, a;
                if (line[0] == 'B' && p.Length >= 2 && ProcFormat.TryMinute(p[1], out at))
                {
                    partStart.Add(at);
                    partLast.Add(-1);
                }
                else if (line[0] == 'M' && p.Length >= 6)
                {
                    var m = new ProcMinute { Window = p[5] == "1", Part = partStart.Count - 1 };
                    if (!ProcFormat.TryMinute(p[1], out m.At) || !ProcFormat.TryInt(p[2], out id) || !ProcFormat.TryNum(p[3], out m.Cpu) || !ProcFormat.TryInt(p[4], out m.Ram)) continue;
                    if (!deleted.Contains(id)) Program(id).Minutes.Add(m);
                }
                else if (line[0] == 'T' && p.Length >= 8)
                {
                    var t = new ProcTotal { Paused = p[7] == "1" };
                    if (!ProcFormat.TryMinute(p[1], out at) || !ProcFormat.TryNum(p[2], out t.Cpu) || !ProcFormat.TryNum(p[3], out t.Gpu) || !ProcFormat.TryNum(p[4], out t.Video)
                        || !ProcFormat.TryInt(p[5], out t.IdleSec) || !ProcFormat.TryInt(p[6], out t.Cores)) continue;
                    Totals[at] = t;
                    partLast[partLast.Count - 1] = at;
                }
                else if (line[0] == 'S' && p.Length >= 5)
                {
                    DateTime start;
                    if (!ProcFormat.TryTime(p[1], Day, out start) || !ProcFormat.TryInt(p[2], out id) || !ProcFormat.TryInt(p[3], out a) || deleted.Contains(id)) continue;
                    var r = Run(runs, id, (uint)a, start);
                    r.Part = partStart.Count - 1;
                    int parent;
                    if (r.Parent == ProcFormat.ParentUnknown && ProcFormat.TryParent(p[4], out parent)) r.Parent = deleted.Contains(parent) ? ProcFormat.ParentDeleted : parent;
                }
                else if (line[0] == 'E' && p.Length >= 6)
                {
                    DateTime start, end; double cpu;
                    if (!ProcFormat.TryTime(p[1], Day, out end) || !ProcFormat.TryInt(p[2], out id) || !ProcFormat.TryInt(p[3], out a) || !ProcFormat.TryTime(p[4], Day, out start)
                        || !ProcFormat.TryNum(p[5], out cpu) || deleted.Contains(id)) continue;
                    var r = Run(runs, id, (uint)a, start);
                    r.End = end;
                    r.CpuSec = cpu;
                }
            }
        }

        ProcRun Run(Dictionary<string, ProcRun> runs, int id, uint pid, DateTime start)
        {
            string key = id + "|" + pid + "|" + start.Ticks;
            ProcRun r;
            if (runs.TryGetValue(key, out r)) return r;
            runs[key] = r = new ProcRun { Pid = pid, Start = start };
            Program(id).Runs.Add(r);
            return r;
        }

        // ---------- 자리 비움 ----------

        /// <summary>
        /// PC 사용(U) 구간 밖이면 자리 비움이다. U 안이라도 마지막 입력 뒤 기준보다 오래 지났으면 "입력 없음"이고, 그 마지막 입력까지 되감는다 (U의 시작보다 앞으로는 가지 않는다).
        /// 1분 기록 줄은 그 분의 00초를 늘 포함하므로 그 순간의 상태로 정한다.
        /// </summary>
        void FindAway(List<RawSeg> used, int idleMinutes)
        {
            var from = new int[DayMinutes];   // 그 분을 담은 U 구간의 첫 분 (-1 = U 밖)
            for (int m = 0; m < DayMinutes; m++) from[m] = -1;
            foreach (var u in used)
            {
                int first = (int)Math.Ceiling((u.Start - Day).TotalMinutes), end = (int)Math.Ceiling((u.End - Day).TotalMinutes);
                for (int m = first; m < end && m < DayMinutes; m++) from[m] = first;
            }
            for (int m = 0; m < DayMinutes; m++)
            {
                if (from[m] < 0) { Away[m] = true; continue; }
                var t = Totals[m];
                if (t == null || t.IdleSec < idleMinutes * 60) continue;
                for (int b = m; b >= from[m] && b >= m - t.IdleSec / 60 && !NoInput[b] && Totals[b] != null; b--) NoInput[b] = true;
            }
        }

        /// <summary>자리에 없던 것으로 세는 분인지 (자리 비움·잠금·입력 없음).</summary>
        public bool IsAway(int minute) { return Away[minute] || NoInput[minute]; }

        // ---------- 쓴 양 ----------

        void AddHours(string dir, ICollection<int> deleted)
        {
            var covered = new bool[DayMinutes];
            string f = ProcFormat.SumFile(dir, Day);
            if (File.Exists(f)) ReadSumFile(f, deleted, covered);

            int cores = 1;
            for (int m = 0; m < DayMinutes; m++) if (Totals[m] != null) { cores = Math.Max(1, Totals[m].Cores); break; }
            foreach (var p in Programs.Values)
            {
                foreach (var m in p.Minutes)
                {
                    if (covered[m.At]) continue;
                    var h = p.Hour(m.At / 60);
                    double sec = m.Cpu * 0.6;   // 1분의 %
                    h.Cpu += sec;
                    if (!m.Window) h.Back += sec;
                    h.CpuMax = Math.Max(h.CpuMax, m.Cpu);
                    h.RamSum += m.Ram; h.RamCount++;
                    h.RamMax = Math.Max(h.RamMax, m.Ram);
                    h.Cores = CoresAt(m.At, cores);
                }
            }
            foreach (var p in Programs.Values)
            {
                var running = Running(p);
                var window = Windowed(p, running);
                for (int m = 0; m < DayMinutes; m++)
                {
                    if (covered[m] || !running[m] || Totals[m] == null || Totals[m].Paused) continue;
                    var h = p.Hours[m / 60];
                    if (h == null) continue;    // 그 시간에 쓴 것이 없으면 적지 않는다 (1시간 요약과 같게)
                    h.Minutes++;
                    if (window[m]) h.WindowMinutes++;
                }
            }
        }

        int CoresAt(int minute, int otherwise) { return Totals[minute] != null && Totals[minute].Cores > 0 ? Totals[minute].Cores : otherwise; }

        void ReadSumFile(string path, ICollection<int> deleted, bool[] covered)
        {
            string today = ProcFormat.Hour(Day).Substring(0, 2);
            foreach (var line in AtomicFile.ReadLinesShared(path))
            {
                if (line.Length < 6 || line[1] != '\t' || string.CompareOrdinal(line, 2, today, 0, 2) != 0) continue;
                DateTime hour;
                int id;
                ProcUse u;
                if (line[0] == 'C')
                {
                    var p = line.Split('\t');
                    int from, to;
                    if (p.Length < 4 || !ProcFormat.TryHour(p[1], Day, out hour) || !ProcFormat.TryInt(p[2], out from) || !ProcFormat.TryInt(p[3], out to)) continue;
                    for (int m = Math.Max(0, from); m <= to && m < 60; m++) covered[hour.Hour * 60 + m] = true;
                }
                else if (TryHourRow(line, Day, out hour, out id, out u) && !deleted.Contains(id)) Program(id).Hour(hour.Hour).Add(u);
            }
        }

        /// <summary>1시간 요약의 H 줄. month는 그 파일의 달.</summary>
        public static bool TryHourRow(string line, DateTime month, out DateTime hour, out int id, out ProcUse use)
        {
            hour = default(DateTime); id = 0; use = null;
            if (line.Length < 2 || line[0] != 'H' || line[1] != '\t') return false;
            var p = line.Split('\t');
            if (p.Length < 11) return false;
            var u = new ProcUse();
            int ram, ramMax;
            if (!ProcFormat.TryHour(p[1], month, out hour) || !ProcFormat.TryInt(p[2], out id) || !ProcFormat.TryNum(p[3], out u.Cpu) || !ProcFormat.TryNum(p[4], out u.CpuMax)
                || !ProcFormat.TryInt(p[5], out ram) || !ProcFormat.TryInt(p[6], out ramMax) || !ProcFormat.TryNum(p[7], out u.Back)
                || !ProcFormat.TryInt(p[8], out u.Minutes) || !ProcFormat.TryInt(p[9], out u.WindowMinutes) || !ProcFormat.TryInt(p[10], out u.Cores)) return false;
            u.RamMax = ramMax; u.RamSum = (double)ram * u.Minutes; u.RamCount = u.Minutes;   // 같은 시간의 줄이 둘이면 돌고 있던 분으로 가중한다
            use = u;
            return true;
        }

        void AddAway(DateTime now)
        {
            foreach (var p in Programs.Values)
            {
                foreach (var m in p.Minutes)
                {
                    if (!IsAway(m.At)) continue;
                    var h = p.Hour(m.At / 60);
                    h.Away += m.Cpu * 0.6;
                    if (!m.Window) h.AwayBack += m.Cpu * 0.6;
                }
                var running = Running(p);
                for (int m = 0; m < DayMinutes; m++)
                    if (running[m] && IsAway(m) && Totals[m] != null && !Totals[m].Paused && p.Hours[m / 60] != null) p.Hours[m / 60].AwayMinutes++;
            }
        }

        /// <summary>분마다 그 프로그램이 돌고 있었는지. 끝난 때를 모르는 프로세스는 마지막으로 적힌 부분의 끝까지로 본다.</summary>
        public bool[] Running(ProcDayProgram p)
        {
            var on = new bool[DayMinutes];
            foreach (var r in p.Runs)
            {
                int from = Math.Max(0, (int)Math.Floor((r.Start - Day).TotalMinutes) + 1);      // 시작한 뒤 처음 오는 1분 기록부터
                int to = r.End == null ? partLast[r.Part] : Math.Min(DayMinutes - 1, (int)Math.Ceiling((r.End.Value - Day).TotalMinutes));
                for (int m = from; m <= to; m++) on[m] = true;
            }
            return on;
        }

        /// <summary>분마다 그 프로그램의 창이 있었는지. 창 유무가 바뀐 분에는 늘 줄이 있으므로, 줄이 없는 분은 앞 줄의 상태가 이어진 것이다 (B 줄에서는 "없음"으로 돌아간다).</summary>
        public bool[] Windowed(ProcDayProgram p, bool[] running)
        {
            var on = new bool[DayMinutes];
            for (int i = 0; i < p.Minutes.Count; i++)
            {
                var row = p.Minutes[i];
                if (!row.Window) continue;
                int end = row.Part + 1 < partStart.Count ? partStart[row.Part + 1] : DayMinutes;
                if (i + 1 < p.Minutes.Count) end = Math.Min(end, p.Minutes[i + 1].At);
                on[row.At] = true;
                for (int m = row.At + 1; m < end && running[m]; m++) on[m] = true;
            }
            return on;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UsageTracker
{
    /// <summary>파일에서 읽은 구간 하나. 해석 캐시와 함께 쓰므로 값을 고치지 않는다.</summary>
    class RawSeg
    {
        public char Kind;
        public string AppId;
        public DateTime Start, End;
        public double Seconds { get { return (End - Start).TotalSeconds; } }
    }

    /// <summary>기간 집계 결과. 키는 앱 ID 또는 묶음(그룹) 키.</summary>
    sealed class UsageSummary
    {
        public DateTime From, To;
        public readonly Dictionary<string, double> AppActive = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);   // 묶기 전 앱 ID별 활성 (실행만 한 앱은 0)
        public readonly Dictionary<string, double> Active = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> Running = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double[]> HourlyActive = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        public readonly double[] HourlyAll = new double[24];
        // 날짜별 활성 시간 (주·월·년 추이 그래프)
        public readonly Dictionary<string, Dictionary<DateTime, double>> DailyActive = new Dictionary<string, Dictionary<DateTime, double>>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<DateTime, double> DailyAll = new Dictionary<DateTime, double>();
        public double PcOn, PcUsed;
        public DateTime FirstActive = DateTime.MaxValue, LastActive = DateTime.MinValue;
        public readonly List<RawSeg> ActiveSegments = new List<RawSeg>();   // 타임라인용 (키로 바꾼 AppId, 일 보기에서만 채움)
    }

    /// <summary>sessions-YYYY-MM.tsv를 읽어 기간별로 집계한다. 화면 모드에서만 쓴다.</summary>
    static class UsageReader
    {
        sealed class OpenSeg
        {
            public char Kind;
            public string AppId;
            public DateTime Start, FileMonth, FileFlush;
        }

        /// <summary>
        /// [from, to) 구간과 겹치는 구간을 읽어 잘라 돌려준다.
        /// 아직 닫히지 않은 구간(O)은 기록 모드가 실행 중이면 지금까지, 아니면 마지막 저장 시점까지로 본다.
        /// keep을 주면 그 앱 ID의 구간만, kindFilter를 주면 그 종류(A·R 등)만 돌려준다.
        /// </summary>
        public static List<RawSeg> Read(string dir, DateTime from, DateTime to, DateTime now, bool recorderAlive, Func<string, bool> keep = null, char kindFilter = '\0')
        {
            var result = new List<RawSeg>();
            if (to <= from) return result;
            var open = new Dictionary<string, OpenSeg>(StringComparer.Ordinal);
            bool sawNowMonth = false;

            // 비정상 종료 구간은 다음 달 파일에서 닫힐 수 있으므로 한 달 앞부터 읽는다
            var month = new DateTime(from.Year, from.Month, 1).AddMonths(-1);
            var nowMonth = new DateTime(now.Year, now.Month, 1);
            // 열린 구간(O)의 짝은 다음 달 파일에 있을 수 있으므로 한 달 뒤까지 읽되, 현재 달(nowMonth)은 넘기지 않는다
            var lastMonth = new DateTime(to.AddTicks(-1).Year, to.AddTicks(-1).Month, 1).AddMonths(1);
            if (lastMonth > nowMonth) lastMonth = nowMonth;
            var openStarts = new HashSet<long>();
            for (; month <= lastMonth; month = month.AddMonths(1))
            {
                var pf = Parse(SessionFormat.FileFor(dir, month));
                if (pf == null) continue;
                if (month == nowMonth) sawNowMonth = true;
                foreach (var r in pf.Records)
                {
                    if (r.Paired) continue;
                    if (kindFilter != '\0' && r.Kind != kindFilter) continue;
                    if (keep != null && !keep(r.AppId)) continue;
                    if (r.Open)
                    {
                        open[OpenKey(r.Kind, r.Start, r.AppId)] = new OpenSeg { Kind = r.Kind, AppId = r.AppId, Start = r.Start, FileMonth = month, FileFlush = r.End };
                        openStarts.Add(r.Start.Ticks);
                        continue;
                    }
                    // 열린 구간의 짝(같은 종류·시작·앱의 끝난 구간)이면 열린 목록에서 뺀다 (같은 파일 안의 짝은 해석할 때 이미 뺐다)
                    if (openStarts.Count > 0 && openStarts.Contains(r.Start.Ticks)) open.Remove(OpenKey(r.Kind, r.Start, r.AppId));
                    if (r.Start >= from && r.End <= to) { if (r.End > r.Start) result.Add(r); }   // 자를 필요가 없으면 그대로 쓴다
                    else Add(result, r.Kind, r.AppId, r.Start, r.End, from, to);
                }
            }

            // 과거 달의 미복구 O가 다음 달 lastFlush나 현재(now)까지 이어져 유령 시간이 생기지 않게,
            // 현재 달(또는 새 달 파일이 아직 없을 때의 전달) O만 now까지 연장하고 이전 달 O는 해당 O 뒤의 마지막 F로 자른다.
            bool reachesNow = lastMonth == nowMonth;
            DateTime prevMonth = nowMonth.AddMonths(-1);
            foreach (var o in open.Values)
            {
                bool isCurrent = o.FileMonth == nowMonth || (o.FileMonth == prevMonth && !sawNowMonth);
                DateTime openEnd = (recorderAlive && reachesNow && isCurrent) ? now : (o.FileFlush > now ? now : o.FileFlush);
                if (openEnd <= o.Start) continue;
                // 열린 구간은 자정 분할 전이므로 날짜별로 나눈다
                DateTime a = o.Start;
                while (a.Date < openEnd.Date) { Add(result, o.Kind, o.AppId, a, a.Date.AddDays(1), from, to); a = a.Date.AddDays(1); }
                Add(result, o.Kind, o.AppId, a, openEnd, from, to);
            }
            return result;
        }

        static void Add(List<RawSeg> list, char kind, string app, DateTime s, DateTime e, DateTime from, DateTime to)
        {
            if (e <= from || s >= to) return;
            if (s < from) s = from;
            if (e > to) e = to;
            if (e > s) list.Add(new RawSeg { Kind = kind, AppId = app, Start = s, End = e });
        }

        static string OpenKey(char kind, DateTime start, string app)
        {
            return kind.ToString() + start.Ticks + "|" + app;
        }

        // ---------- 월 파일 해석 캐시 (화면 모드 프로세스 안에서만 산다) ----------

        /// <summary>파일의 한 줄. 열린 구간('O' 줄)이면 End는 그 뒤에 나온 마지막 저장 시각.</summary>
        sealed class Rec : RawSeg
        {
            public bool Open;        // 'O' 줄
            public bool Paired;      // 같은 파일에서 짝(끝난 구간)이 나온 'O' 줄: 볼 필요가 없다
        }

        sealed class ParsedFile
        {
            public long Length;
            public DateTime WriteTime;
            public readonly List<Rec> Records = new List<Rec>();
            public DateTime LastFlush = DateTime.MinValue;
        }

        static readonly Dictionary<string, ParsedFile> cache = new Dictionary<string, ParsedFile>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> appIds = new Dictionary<string, string>(StringComparer.Ordinal);   // 같은 앱 ID 문자열 공유

        /// <summary>
        /// 월 파일을 해석한다. 크기·수정 시각이 그대로면 이전 결과를 쓴다 (지난달 파일은 바뀌지 않으므로
        /// 1분마다 갱신해도 이번 달 파일만 다시 읽는다). 파일이 없으면 null.
        /// </summary>
        static ParsedFile Parse(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { cache.Remove(path); return null; }
            ParsedFile pf;
            if (cache.TryGetValue(path, out pf) && pf.Length == fi.Length && pf.WriteTime == fi.LastWriteTimeUtc) return pf;

            pf = new ParsedFile { Length = fi.Length, WriteTime = fi.LastWriteTimeUtc };
            // 파일 순서대로 각 열린 구간(O) 뒤에 나온 마지막 F를 r.End에 기록 (DST 회귀·시계 되돌림 전의 큰 F와 섞이지 않게)
            var openInFile = new List<Rec>();   // 동시에 열린 구간은 많아야 수십 개라 차례로 찾는다
            foreach (var line in AtomicFile.ReadLinesShared(path))
            {
                char kind; DateTime s, e; string app;
                if (SessionFormat.TryReadClosed(line, out kind, out s, out e, out app))   // 거의 모든 줄
                {
                    app = Intern(app);
                    pf.Records.Add(new Rec { Kind = kind, Start = s, End = e, AppId = app });
                    int i = IndexOf(openInFile, kind, s, app);
                    if (i >= 0) { openInFile[i].Paired = true; openInFile.RemoveAt(i); }
                    continue;
                }
                var p = line.Split('\t');
                if (SessionFormat.IsOpen(p) && SessionFormat.TryParseTime(p[2], out s))
                {
                    var rec = new Rec { Kind = p[1][0], Open = true, Start = s, End = DateTime.MinValue, AppId = Intern(p[3]) };
                    pf.Records.Add(rec);
                    int i = IndexOf(openInFile, rec.Kind, s, rec.AppId);
                    if (i >= 0) openInFile[i] = rec; else openInFile.Add(rec);
                }
                else if (SessionFormat.IsFlush(p) && SessionFormat.TryParseTime(p[1], out s))
                {
                    if (s > pf.LastFlush) pf.LastFlush = s;
                    foreach (var o in openInFile)
                        if (s >= o.Start) o.End = s;
                }
                // 그 밖의 줄(버전, 쓰다 만 줄)은 무시
            }
            cache[path] = pf;
            return pf;
        }

        static int IndexOf(List<Rec> open, char kind, DateTime start, string app)
        {
            for (int i = 0; i < open.Count; i++)
                if (open[i].Start == start && open[i].Kind == kind && (object)open[i].AppId == (object)app) return i;   // 앱 ID는 Intern으로 같은 문자열을 함께 쓴다
            return -1;
        }

        static string Intern(string s)
        {
            string v;
            if (appIds.TryGetValue(s, out v)) return v;
            appIds[s] = s;
            return s;
        }

        /// <summary>
        /// 구간을 키(앱 또는 묶음)별로 집계한다.
        /// 실행 시간과 PC 시간은 겹치는 구간을 합집합으로 계산한다 (묶음 안의 두 exe가 동시에 실행돼도 두 번 세지 않음).
        /// collectTimeline이 false면(주·월·년 보기) ActiveSegments 복사·정렬을 건너뛴다.
        /// </summary>
        public static UsageSummary Summarize(List<RawSeg> segs, Func<string, string> keyOf, DateTime from, DateTime to, bool collectTimeline = true)
        {
            var sum = new UsageSummary { From = from, To = to };
            // 1년이면 구간은 수십만 개, 앱은 수백 개다: 구간마다 앱의 칸만 한 번 찾고, 키(묶음·숨김)는 앱마다 한 번만 구한다
            var apps = new Dictionary<string, AppSum>(StringComparer.Ordinal);
            var keys = new Dictionary<string, KeySum>(StringComparer.OrdinalIgnoreCase);
            var all = new KeySum();
            var pcOn = new List<RawSeg>();
            var pcUsed = new List<RawSeg>();

            foreach (var s in segs)
            {
                if (s.Kind == 'P') { pcOn.Add(s); continue; }
                if (s.Kind == 'U') { pcUsed.Add(s); continue; }
                if (s.Kind != 'A' && s.Kind != 'R') continue;
                AppSum app;
                if (!apps.TryGetValue(s.AppId, out app))
                {
                    string name = keyOf(s.AppId);
                    KeySum found;
                    if (!keys.TryGetValue(name, out found)) keys[name] = found = new KeySum { Name = name };
                    apps[s.AppId] = app = new AppSum { Key = found };
                }
                var key = app.Key;
                if (s.Kind == 'R') { key.Running.Add(s); continue; }

                double sec = s.Seconds;
                app.Active += sec;
                key.Add(s, sec);
                all.Add(s, sec);
                if (s.Start < sum.FirstActive) sum.FirstActive = s.Start;
                if (s.End > sum.LastActive) sum.LastActive = s.End;
                if (collectTimeline) sum.ActiveSegments.Add(new RawSeg { Kind = 'A', AppId = key.Name, Start = s.Start, End = s.End });
            }

            foreach (var kv in apps) { double v; sum.AppActive.TryGetValue(kv.Key, out v); sum.AppActive[kv.Key] = v + kv.Value.Active; }
            foreach (var k in keys.Values)
            {
                if (k.Used) { sum.Active[k.Name] = k.Active; sum.HourlyActive[k.Name] = k.Hours; sum.DailyActive[k.Name] = k.Days; }
                if (k.Running.Count > 0) sum.Running[k.Name] = UnionSeconds(k.Running);
            }
            Array.Copy(all.Hours, sum.HourlyAll, 24);
            foreach (var kv in all.Days) sum.DailyAll[kv.Key] = kv.Value;
            sum.PcOn = UnionSeconds(pcOn);
            sum.PcUsed = UnionSeconds(pcUsed);
            if (collectTimeline) sum.ActiveSegments.Sort((a, b) => a.Start.CompareTo(b.Start));
            return sum;
        }

        sealed class AppSum { public KeySum Key; public double Active; }

        /// <summary>한 키(앱 또는 묶음)를 모으는 칸.</summary>
        sealed class KeySum
        {
            public string Name;
            public bool Used;        // 활성 구간이 있었는지
            public double Active;
            public readonly double[] Hours = new double[24];
            public readonly Dictionary<DateTime, double> Days = new Dictionary<DateTime, double>();
            public readonly List<RawSeg> Running = new List<RawSeg>();

            public void Add(RawSeg s, double sec)
            {
                Used = true;
                Active += sec;
                AddHourly(Hours, s.Start, s.End);
                DateTime day = s.Start.Date;   // 구간은 자정에서 이미 나뉘어 있다
                double v; Days.TryGetValue(day, out v); Days[day] = v + sec;
            }
        }

        static void AddHourly(double[] hours, DateTime s, DateTime e)
        {
            while (s < e)
            {
                long hour = s.Ticks / TimeSpan.TicksPerHour;
                var next = new DateTime((hour + 1) * TimeSpan.TicksPerHour);
                if (next > e) next = e;
                hours[hour % 24] += (next - s).TotalSeconds;
                s = next;
            }
        }

        /// <summary>
        /// 앱(들)이 마지막으로 활성(kind='A') 또는 실행(kind='R', CLI용)이었던 시각.
        /// 지금 그 상태이고 기록 모드가 살아 있으면 now. 최근 24개월만 찾는다.
        /// </summary>
        public static DateTime? LastUsed(string dir, ICollection<string> ids, DateTime now, char kind = 'A', bool recorderAlive = true)
        {
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            var month = new DateTime(now.Year, now.Month, 1);
            // 해석 캐시를 쓰므로, 화면에 보이는 기간의 파일은 다시 읽지 않는다
            bool sawCurrentMonth = false;
            for (int i = 0; i < 24; i++, month = month.AddMonths(-1))
            {
                var pf = Parse(SessionFormat.FileFor(dir, month));
                if (pf == null) continue;
                if (i == 0) sawCurrentMonth = true;
                DateTime best = DateTime.MinValue;
                // 그룹 내 여러 앱이 같은 초(예: 자정 분할)에 시작해도 서로 지워지지 않게 앱 ID까지 키에 포함한다
                var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in pf.Records)
                {
                    if (r.Kind != kind || r.Paired || !set.Contains(r.AppId)) continue;
                    string k = r.AppId + "|" + r.Start.Ticks;
                    if (r.Open) { open.Add(k); continue; }
                    if (r.End > best) best = r.End;
                    open.Remove(k);
                }
                if (open.Count > 0 && (i == 0 || (i == 1 && !sawCurrentMonth)))
                {
                    if (recorderAlive) return now;
                    if (pf.LastFlush > best) best = pf.LastFlush;
                }
                if (best > DateTime.MinValue) return best;
            }
            return null;
        }

        /// <summary>가장 오래된 기록 파일의 달 1일. 기록이 없으면 null.</summary>
        public static DateTime? FirstMonth(string dir)
        {
            if (!Directory.Exists(dir)) return null;
            DateTime? best = null;
            foreach (var f in Directory.GetFiles(dir, SessionFormat.FilePattern))
            {
                string n = Path.GetFileNameWithoutExtension(f);   // sessions-YYYY-MM
                DateTime m;
                if (n.Length == 16 && DateTime.TryParseExact(n.Substring(9), "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out m) && (best == null || m < best.Value))
                    best = m;
            }
            return best;
        }

        /// <summary>가장 처음 기록된 구간의 시작 시각 (가장 오래된 월 파일에서). 기록이 없으면 null.</summary>
        public static DateTime? FirstRecord(string dir, DateTime? firstMonth = null)
        {
            var fm = firstMonth ?? FirstMonth(dir);
            if (fm == null) return null;
            for (var m = fm.Value; m <= DateTime.Today; m = m.AddMonths(1))
            {
                var pf = Parse(SessionFormat.FileFor(dir, m));
                if (pf == null || pf.Records.Count == 0) continue;
                DateTime best = DateTime.MaxValue;
                foreach (var r in pf.Records) if (r.Start < best) best = r.Start;
                return best;
            }
            return null;
        }

        /// <summary>
        /// 상세 패널의 "전체"·"최근 2주"·"마지막 사용"을 한 번의 읽기로 함께 계산한다.
        /// </summary>
        public static void AppStats(string dir, ICollection<string> ids, char kind, DateTime? firstMonth, DateTime recentFrom, DateTime tomorrow, DateTime now, bool recorderAlive,
            out double allSeconds, out double recentSeconds, out DateTime? lastUsed)
        {
            allSeconds = 0; recentSeconds = 0; lastUsed = null;
            if (firstMonth == null || ids == null || ids.Count == 0) return;
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            var segs = Read(dir, firstMonth.Value, tomorrow, now, recorderAlive, set.Contains, kind);
            allSeconds = UnionSeconds(segs);
            if (segs.Count > 0)
            {
                DateTime maxEnd = DateTime.MinValue;
                var recent = new List<RawSeg>();
                foreach (var s in segs)
                {
                    if (s.End > maxEnd) maxEnd = s.End;
                    if (s.End <= recentFrom || s.Start >= tomorrow) continue;
                    DateTime rs = s.Start < recentFrom ? recentFrom : s.Start;
                    DateTime re = s.End > tomorrow ? tomorrow : s.End;
                    if (re > rs) recent.Add(new RawSeg { Kind = s.Kind, AppId = s.AppId, Start = rs, End = re });
                }
                if (maxEnd > DateTime.MinValue) lastUsed = maxEnd;
                recentSeconds = UnionSeconds(recent);
            }
            if (lastUsed == null) lastUsed = LastUsed(dir, ids, now, kind, recorderAlive);
        }

        /// <summary>
        /// 날짜별 사용 시간에서 [from, to) 중 minSeconds 이상 쓴 날 수와, 그런 날이 가장 길게 이어진 일수.
        /// </summary>
        public static int DaysUsed(IDictionary<DateTime, double> daily, DateTime from, DateTime to, double minSeconds, out int longestStreak)
        {
            int days = 0, run = 0;
            longestStreak = 0;
            for (var d = from.Date; d < to; d = d.AddDays(1))
            {
                double v;
                if (daily != null && daily.TryGetValue(d, out v) && v >= minSeconds)
                {
                    days++; run++;
                    if (run > longestStreak) longestStreak = run;
                }
                else run = 0;
            }
            return days;
        }

        public static double UnionSeconds(List<RawSeg> list)
        {
            if (list.Count == 0) return 0;
            // 한 앱의 구간은 거의 늘 이미 시간순이다
            for (int i = 1; i < list.Count; i++)
                if (list[i].Start < list[i - 1].Start) { list.Sort((a, b) => a.Start.CompareTo(b.Start)); break; }
            double total = 0;
            DateTime cs = list[0].Start, ce = list[0].End;
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].Start <= ce) { if (list[i].End > ce) ce = list[i].End; }
                else { total += (ce - cs).TotalSeconds; cs = list[i].Start; ce = list[i].End; }
            }
            return total + (ce - cs).TotalSeconds;
        }
    }
}

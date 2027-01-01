using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace UsageTracker.Ui
{
    /// <summary>프로세스 탭: 그래프와 상세 정보.</summary>
    partial class ProcessView
    {
        static readonly CultureInfo Ko = CultureInfo.GetCultureInfo("ko-KR");

        // ---------- 칸 ----------

        /// <summary>일 보기에서 1분 기록이 있으면 1분마다, 없으면(보관 기간이 지남) 1시간마다.</summary>
        bool ByMinute { get { return report.Day != null; } }

        int Slots { get { return ByMinute ? ProcDay.DayMinutes : report.SlotCount; } }

        string AxisText(int i)
        {
            if (period == Period.Day) { int step = ByMinute ? 180 : 3; return i % step == 0 ? i / (ByMinute ? 60 : 1) + "시" : null; }
            if (period == Period.Week) return i % 24 == 0 ? from.AddDays(i / 24).ToString("d일 (ddd)", Ko) : null;
            return i == 0 || (i + 1) % 5 == 0 ? (i + 1).ToString() : null;
        }

        string SlotText(int i)
        {
            if (period == Period.Day) return ByMinute ? (i / 60).ToString("00") + ":" + (i % 60).ToString("00") : i + "시–" + (i + 1) + "시";
            if (period == Period.Week) return from.AddHours(i).ToString("M월 d일 (ddd) H시", Ko) + "–" + (i % 24 + 1) + "시";
            return from.AddDays(i).ToString("M월 d일 (ddd)", Ko);
        }

        ProcShade[] Shades()
        {
            var s = new ProcShade[Slots];
            if (period == Period.Month) return null;
            for (int i = 0; i < s.Length; i++)
            {
                if (ByMinute)
                {
                    var t = report.Day.Totals[i];
                    if (t != null) s[i] = t.Paused ? ProcShade.Paused : report.Day.Away[i] ? ProcShade.Away : report.Day.NoInput[i] ? ProcShade.NoInput : ProcShade.None;
                }
                else if (report.Pc[i].AwayMinutes * 2 > report.Pc[i].Minutes) s[i] = ProcShade.Away;
            }
            return s;
        }

        static string ShadeText(ProcShade s) { return s == ProcShade.Paused ? "\n일시정지" : s == ProcShade.Away ? "\n자리 비움" : s == ProcShade.NoInput ? "\n입력 없음" : ""; }

        // ---------- PC 전체 ----------

        void ShowPc()
        {
            var p = new ProcPlot { Slots = Slots, Axis = AxisText, Value = v => v.ToString("0.#", CultureInfo.InvariantCulture) + "%", Shades = Shades(), ShadeLegend = true };
            bool month = period == Period.Month;
            p.Caption = month ? "PC 전체 · 날짜별 자리 비움 중 평균" : ByMinute ? "PC 전체 · 1분마다" : "PC 전체 · 1시간 평균";
            var cpu = new double[p.Slots]; var gpu = new double[p.Slots];
            bool any = false; double max = 0;
            for (int i = 0; i < p.Slots; i++)
            {
                if (ByMinute) { var t = report.Day.Totals[i]; cpu[i] = t == null ? double.NaN : t.Cpu; gpu[i] = t == null ? double.NaN : t.Gpu; }
                else { var t = report.Pc[i]; bool has = month ? t.AwayMinutes > 0 : t.Minutes > 0; cpu[i] = !has ? double.NaN : month ? t.AwayCpu : t.Cpu; gpu[i] = !has ? double.NaN : month ? t.AwayGpu : t.Gpu; }
                any |= !double.IsNaN(cpu[i]);
                max = Math.Max(max, Math.Max(double.IsNaN(cpu[i]) ? 0 : cpu[i], double.IsNaN(gpu[i]) ? 0 : gpu[i]));
            }
            p.Lines.Add(new ProcPlot.Line { Name = "CPU", Color = theme.Accent, Values = cpu });
            p.Lines.Add(new ProcPlot.Line { Name = "GPU", Color = theme.SlotColor(1), Values = gpu });
            p.Bars = month;
            p.Top = month ? ProcChart.NiceTop(Math.Max(10, max)) : 100;
            if (!any) p.Empty = now >= report.From && now < report.To ? "아직 기록이 없습니다. 켠 뒤 1분쯤 지나면 보입니다." : "이 기간에는 프로세스 기록이 없습니다.";
            p.Tip = i =>
            {
                if (ByMinute)
                {
                    var t = report.Day.Totals[i];
                    if (t == null) return SlotText(i) + "\n기록 없음 (꺼짐·절전)";
                    return SlotText(i) + "\nCPU " + Percent(t.Cpu) + "\nGPU " + Percent(t.Gpu) + (t.Video > 0 ? "\nGPU 영상 " + Percent(t.Video) : "") + ShadeText(p.Shades[i])
                        + (t.IdleSec >= 60 ? "\n마지막 입력 " + Fmt.Short(t.IdleSec) + " 전" : "");
                }
                var h = report.Pc[i];
                if (h.Minutes == 0) return SlotText(i) + "\n기록 없음";
                if (!month) return SlotText(i) + "\nCPU " + Percent(h.Cpu) + "\nGPU " + Percent(h.Gpu) + (h.Video > 0 ? "\nGPU 영상 " + Percent(h.Video) : "") + (h.AwayMinutes > 0 ? "\n자리 비움 " + Fmt.Short(h.AwayMinutes * 60.0) : "");
                return SlotText(i) + "\n자리 비움 " + Fmt.Short(h.AwayMinutes * 60.0) + " 동안 CPU " + Percent(h.AwayCpu) + ", GPU " + Percent(h.AwayGpu) + (h.AwayVideo > 0 ? ", GPU 영상 " + Percent(h.AwayVideo) : "")
                    + "\n하루 전체 CPU " + Percent(h.Cpu) + ", GPU " + Percent(h.Gpu);
            };
            pcChart.Set(p);
        }

        // ---------- 고른 프로그램 ----------

        /// <summary>필터가 세는 만큼.</summary>
        double Counted(ProcUse u) { return u == null ? 0 : awayBox.Checked ? backBox.Checked ? u.AwayBack : u.Away : backBox.Checked ? u.Back : u.Cpu; }

        void ShowProgram(ProcStat s)
        {
            if (s == null)
            {
                cpuChart.Set(new ProcPlot { Caption = "CPU", Empty = "목록에서 프로그램을 고르면 CPU와 메모리가 보입니다." });
                ramChart.Set(new ProcPlot { Caption = "메모리", Empty = "" });
                return;
            }
            int n = Slots;
            bool month = period == Period.Month, minute = ByMinute;
            var cpu = new double[n]; var ram = new double[n]; var band = month ? null : new bool[n];
            double[] cpuHour = minute ? new double[n] : null, ramHour = minute ? new double[n] : null, dark = month ? new double[n] : null;
            var shades = Shades();
            if (minute && s.Day != null)
            {
                band = report.Day.Windowed(s.Day, report.Day.Running(s.Day));
                foreach (var m in s.Day.Minutes)
                {
                    if (backBox.Checked && m.Window || awayBox.Checked && !report.Day.IsAway(m.At)) continue;
                    var t = report.Day.Totals[m.At];
                    cpu[m.At] += m.Cpu / Math.Max(1, t == null || t.Cores == 0 ? Environment.ProcessorCount : t.Cores);      // 일시정지한 분처럼 한 분에 두 줄이면 더한다
                    ram[m.At] = m.Ram;
                }
            }
            for (int i = 0; i < report.SlotCount; i++)
            {
                var u = s.Slots[i];
                double load = u == null || report.Pc[i].Minutes == 0 ? 0 : Counted(u) / (report.Pc[i].Minutes * 60.0) * 100;
                if (minute)
                    for (int m = i * 60; m < i * 60 + 60; m++) { if (report.Day.Totals[m] == null) continue; cpuHour[m] = load; if (u != null) ramHour[m] = u.RamAvg; }
                else if (month) { cpu[i] = Counted(u); dark[i] = u == null ? 0 : backBox.Checked ? u.AwayBack : u.Away; ram[i] = u == null ? 0 : u.RamMax; }
                else { cpu[i] = load; if (u != null) { ram[i] = u.RamAvg; band[i] = u.WindowMinutes > 0; } }
            }
            string name = NameOf(s);
            Func<double, string> time = v => v >= 3600 ? (v / 3600).ToString("0.#", CultureInfo.InvariantCulture) + "시간" : v >= 60 ? (v / 60).ToString("0.#", CultureInfo.InvariantCulture) + "분" : v.ToString("0.##", CultureInfo.InvariantCulture) + "초";
            var c = new ProcPlot
            {
                Slots = n, Axis = AxisText, Shades = shades, Band = band, Bars = true, Under = cpuHour, Dark = dark,
                Caption = "CPU · " + name + (month ? " (진한 색: 자리 비움 중)" : minute ? " (옅은 색: 1시간 평균)" : " (1시간 평균)"),
                Value = month ? time : v => v.ToString("0.##", CultureInfo.InvariantCulture) + "%",
                Top = month ? ProcChart.NiceTime(cpu.Max()) : ProcChart.NiceTop(Math.Max(0.1, Math.Max(cpu.Max(), minute ? cpuHour.Max() : 0))),
                Empty = Counted(s.Total) > 0 || cpu.Max() > 0 ? null : "이 기간에 CPU를 쓴 기록이 없습니다."
            };
            c.Lines.Add(new ProcPlot.Line { Name = "CPU", Color = theme.Accent, Values = cpu });
            c.Tip = i =>
            {
                if (month) return SlotText(i) + "\nCPU 시간 " + CpuTime(cpu[i]) + "\n자리 비움 중 " + CpuTime(dark[i]);
                string state = ShadeText(shades[i]) + (band[i] ? "\n창 있음" : "");
                if (!minute) return SlotText(i) + "\nCPU " + Percent(cpu[i]) + state;
                if (report.Day.Totals[i] == null) return SlotText(i) + "\n기록 없음 (꺼짐·절전)";
                return SlotText(i) + "\nCPU " + (cpu[i] > 0 ? Percent(cpu[i]) : "거의 쓰지 않음") + "\n이 시간의 평균 " + Percent(cpuHour[i]) + state;
            };
            cpuChart.Set(c);
            var r = new ProcPlot
            {
                Slots = n, Axis = AxisText, Shades = shades, Bars = true, Under = ramHour,
                Caption = month ? "메모리 · 날짜별 최고" : minute ? "메모리 (옅은 색: 1시간 평균)" : "메모리 (1시간 평균)", Value = v => v == 0 ? "0" : Ram(v), Top = ProcChart.NiceRam(Math.Max(ram.Max(), minute ? ramHour.Max() : 0)), Empty = s.Total.RamMax > 0 ? null : ""
            };
            r.Lines.Add(new ProcPlot.Line { Name = "메모리", Color = theme.SlotColor(2), Values = ram });
            r.Tip = i => SlotText(i) + "\n메모리 " + (ram[i] > 0 ? Ram(ram[i]) : minute && ramHour[i] > 0 ? "이 시간의 평균 " + Ram(ramHour[i]) : "기록 없음");
            ramChart.Set(r);
        }

        // ---------- 상세 정보 ----------

        const int MaxRuns = 30;

        void ShowDetail(ProcStat s)
        {
            detail.Fill(s == null ? null : s.Program.Id.ToString(), () => { if (s == null) BuildPeriodSummary(); else BuildProgram(s); });
        }

        void BuildPeriodSummary()
        {
            int on = 0, away = 0;
            double cpu = 0, gpu = 0, acpu = 0, agpu = 0; int gn = 0, agn = 0;
            foreach (var p in report.Pc)
            {
                on += p.Minutes; away += p.AwayMinutes;
                if (p.Minutes > 0 && !double.IsNaN(p.Cpu)) cpu += p.Cpu * p.Minutes;
                if (p.Minutes > 0 && !double.IsNaN(p.Gpu)) { gpu += p.Gpu * p.Minutes; gn += p.Minutes; }
                if (p.AwayMinutes > 0 && !double.IsNaN(p.AwayCpu)) acpu += p.AwayCpu * p.AwayMinutes;
                if (p.AwayMinutes > 0 && !double.IsNaN(p.AwayGpu)) { agpu += p.AwayGpu * p.AwayMinutes; agn += p.AwayMinutes; }
            }
            detail.AddTitle(null, "기간 요약");
            detail.AddField("프로그램", report.Programs.Count + "개");
            int fresh = report.Programs.Values.Count(s => !s.NoPath && IsNew(s));
            detail.AddField("처음 본 것", fresh + "개");
            detail.AddField("기록한 시간", Fmt.Short(on * 60.0));
            detail.AddField("자리 비움", Fmt.Short(away * 60.0));
            if (on > 0)
            {
                detail.AddHeader("PC 전체 평균");
                detail.AddField("CPU", Percent(cpu / on) + (away > 0 ? " (자리 비움 중 " + Percent(acpu / away) + ")" : ""));
                detail.AddField("GPU", gn == 0 ? "읽지 못함" : Percent(gpu / gn) + (agn > 0 ? " (자리 비움 중 " + Percent(agpu / agn) + ")" : ""));
            }
            var top = report.Programs.Values.Where(s => s.Total.Away > 0).OrderByDescending(s => s.Total.Away).Take(3).ToList();
            if (top.Count == 0) return;
            detail.AddHeader("자리 비움 중 CPU를 많이 쓴 것");
            foreach (var s in top) { int id = s.Program.Id; detail.AddPick(null, NameOf(s), CpuTime(s.Total.Away), () => Select(id)); }
        }

        void Select(int id)
        {
            foreach (System.Windows.Forms.ListViewItem item in list.Items)
                if (((Row)item.Tag).Stat.Program.Id == id) { item.Selected = true; item.Focused = true; item.EnsureVisible(); }
            list.Focus();
        }

        void BuildProgram(ProcStat s)
        {
            var g = s.Program; var u = s.Total;
            bool window;
            detail.AddTitle(null, NameOf(s));
            detail.AddField("지금", live.TryGetValue(g.Key, out window) ? window ? "● 창 있음" : "○ 백그라운드" : "꺼짐");

            detail.AddHeader(awayBox.Checked ? "이 기간, 자리 비움 중" : "이 기간");
            double counted = Counted(u);
            int minutes = awayBox.Checked ? u.AwayMinutes : backBox.Checked ? u.Minutes - u.WindowMinutes : u.Minutes;
            detail.AddField("CPU 시간", CpuTime(counted));
            if (!awayBox.Checked) detail.AddField("자리 비움 중", CpuTime(backBox.Checked ? u.AwayBack : u.Away));
            detail.AddField("CPU 평균", minutes > 0 ? Percent(counted / (minutes * 60.0) * 100) : "–");
            if (!awayBox.Checked && !backBox.Checked)
            {
                detail.AddField("CPU 최고 (1분)", u.CpuMax > 0 ? Percent(u.CpuMax) : "–");
                detail.AddField("메모리 평균", u.RamCount > 0 ? Ram(u.RamAvg) : "–");
                detail.AddField("메모리 최고", u.RamMax > 0 ? Ram(u.RamMax) : "–");
                detail.AddField("창이 있던 시간", Fmt.Short(u.WindowMinutes * 60.0));
                detail.AddField("백그라운드로 돈 시간", Fmt.Short((u.Minutes - u.WindowMinutes) * 60.0));
            }

            detail.AddHeader("프로그램");
            detail.AddField("처음 본 때", g.First ? "기록을 켜기 전부터" : g.FirstSeen.ToString("yyyy-MM-dd HH:mm"));
            if (s.IsKernel) detail.AddNote("Windows 자체입니다 (System, Registry, 메모리 압축 등). 실행 파일이 따로 없습니다.");
            else if (s.NoPath) detail.AddNote("어느 파일에서 실행됐는지 Windows가 알려 주지 않는 프로세스입니다. WSL 같은 가상 컴퓨터(vmmemWSL)도 이렇게 보입니다.");
            else
            {
                var file = About(g.Path);
                detail.AddField("서명", file.Sign);
                if (file.Description.Length > 0) detail.AddField("설명", file.Description);
                detail.AddField("경로", g.Path);
                if (file.Exists) detail.AddFileLink(g.Path);
            }
            BuildRuns(s);
        }

        void BuildRuns(ProcStat s)
        {
            if (period != Period.Day)
            {
                detail.AddHeader("켜진 횟수");
                foreach (var x in s.Starts.OrderByDescending(x => x.Count)) detail.AddField(report.ParentName(x.Parent), x.Count + "번 · 마지막 " + x.Last.ToString("M월 d일", Ko));
                if (s.Starts.Count == 0) detail.AddNote("이 기간에 새로 켜지지 않았습니다.");
                else detail.AddNote("왼쪽은 이 프로그램을 띄운 프로그램입니다.");
                return;
            }
            if (s.Day == null) return;
            var runs = s.Day.Runs.OrderByDescending(r => r.Start).ToList();
            detail.AddHeader("켜진 기록 " + runs.Count + "번");
            foreach (var r in runs.Take(MaxRuns))
            {
                string time = r.Start.Date == from ? r.Start.ToString("HH:mm:ss") : r.Start.ToString("M월 d일", Ko);
                bool today = from == now.Date;
                string length = r.End != null ? Fmt.Long((r.End.Value - r.Start).TotalSeconds) : !report.Day.StillRunning(r) || today && !recorderAlive ? "끝난 때 모름" : today ? "켜져 있음" : "다음 날까지";
                detail.AddField(time, length + "\n" + report.ParentName(r.Parent));
            }
            detail.AddNote((runs.Count > MaxRuns ? "가장 최근 " + MaxRuns + "번만 보입니다. " : "") + "시각과 켜져 있던 시간, 그 아래는 띄운 프로그램입니다.");
        }

        // ---------- 파일 정보 (서명 확인은 오래 걸릴 수 있어 뒤에서) ----------

        sealed class FileAbout { public string Sign = "확인 중...", Description = ""; public bool Exists; }
        readonly Dictionary<string, FileAbout> about = new Dictionary<string, FileAbout>(StringComparer.OrdinalIgnoreCase);

        FileAbout About(string path)
        {
            FileAbout a;
            if (about.TryGetValue(path, out a)) return a;
            about[path] = a = new FileAbout();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var b = new FileAbout { Exists = File.Exists(path) };
                try
                {
                    if (b.Exists) b.Description = (FileVersionInfo.GetVersionInfo(path).FileDescription ?? "").Trim();
                    b.Sign = signatures.Get(path).Text;
                }
                catch (Exception ex) { b.Sign = "확인하지 못함"; ErrorLog.Write("proc-file", ex); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        about[path] = b;
                        var s = Selected();
                        if (s != null && s.Program.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ShowDetail(s);
                    }));
                }
                catch (InvalidOperationException) { }      // 그사이 창을 닫았다
            });
            return a;
        }
    }
}

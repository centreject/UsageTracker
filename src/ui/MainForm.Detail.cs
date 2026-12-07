using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>통계 창: 선택한 앱의 상세 패널·그래프·타임라인.</summary>
    partial class MainForm
    {

        void OnSelection()
        {
            if (sum == null) return;
            string key = SelectedKey();
            timeline.Selected = key;
            timeline.Invalidate();

            string who = key == null ? "전체" : NameOf(key);
            Color color = key == null ? Color.Empty : ColorOf(key);
            double[] h = null;
            if (key == null) h = sum.HourlyAll; else sum.HourlyActive.TryGetValue(key, out h);
            hourly.SetData(h, "시간대별 · " + who + (period == Period.Day ? "" : " (기간 합계)"), color);

            // 주·월·년: 날짜별(년은 월별) 추이
            bool showTrend = period != Period.Day;
            trend.Visible = showTrend;
            charts.ColumnStyles[0] = showTrend ? new ColumnStyle(SizeType.Percent, 58) : new ColumnStyle(SizeType.Absolute, 0);
            charts.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, showTrend ? 42 : 100);
            if (showTrend)
            {
                Dictionary<DateTime, double> daily = null;
                if (key == null) daily = sum.DailyAll; else sum.DailyActive.TryGetValue(key, out daily);
                SetTrend(daily ?? new Dictionary<DateTime, double>(), who, color);
            }
            ShowDetail(key);
        }

        void SetTrend(Dictionary<DateTime, double> daily, string who, Color color)
        {
            var ko = CultureInfo.GetCultureInfo("ko-KR");
            DateTime from, to;
            PeriodRange(out from, out to);
            double[] vals; string[] axis, tips;
            // 첫 기록 전 칸은 흐리게 ("기록이 없던 날"과 "기록을 시작하기 전"을 구분)
            DateTime? firstRec = firstRecord;
            if (period == Period.Year)
            {
                vals = new double[12]; axis = new string[12]; tips = new string[12];
                foreach (var kv in daily) vals[kv.Key.Month - 1] += kv.Value;
                for (int m = 0; m < 12; m++) { axis[m] = (m + 1) + "월"; tips[m] = from.Year + "년 " + (m + 1) + "월"; }
                int dimM = firstRec == null ? 0 : firstRec.Value.Year > from.Year ? 12 : firstRec.Value.Year < from.Year ? 0 : firstRec.Value.Month - 1;
                trend.SetBars(vals, axis, tips, "월별 · " + who, color, dimM);
                return;
            }
            int n = (int)(to - from).TotalDays;
            vals = new double[n]; axis = new string[n]; tips = new string[n];
            for (int i = 0; i < n; i++)
            {
                var d = from.AddDays(i);
                double v; daily.TryGetValue(d, out v);
                vals[i] = v;
                axis[i] = period == Period.Week ? d.ToString("ddd", ko)
                        : (d.Day == 1 || d.Day % 5 == 0) ? d.Day.ToString() : null;
                tips[i] = d.ToString("M월 d일 (ddd)", ko);
            }
            int dimD = firstRec == null ? 0 : (int)Math.Max(0, Math.Min(n, (firstRec.Value.Date - from).TotalDays));
            trend.SetBars(vals, axis, tips, "날짜별 · " + who, color, dimD);
        }

        internal static string FormatPeriodEdge(DateTime t, DateTime periodStart, bool isDay)
        {
            return PeriodCalc.FormatEdge(t, periodStart, isDay);
        }

        string lastDetailKey;

        // 오른쪽 패널을 새로 만드는 동안은 그리지 않고, 다 만든 뒤 한 번에 그린다 (1분마다 새로 고칠 때 깜빡이지 않게)
        void ShowDetail(string key) { Redraw.Run(detail, () => BuildDetail(key)); }

        void BuildDetail(string key)
        {
            bool sameKey = string.Equals(key, lastDetailKey, StringComparison.OrdinalIgnoreCase);
            int savedY = sameKey ? -detail.AutoScrollPosition.Y : 0;
            lastDetailKey = key;

            detail.SuspendLayout();
            detail.AutoScrollPosition = Point.Empty;
            detailTip.RemoveAll();
            while (detail.Controls.Count > 0) detail.Controls[0].Dispose();
            detail.RowStyles.Clear();
            detail.RowCount = 0;

            if (key == null) BuildPeriodSummary();
            else if (key == HiddenKey) BuildHiddenDetail();
            else BuildAppDetail(key);

            detail.ResumeLayout(true);
            if (savedY > 0) detail.AutoScrollPosition = new Point(0, savedY);
        }

        void BuildPeriodSummary()
        {
            AddTitle(null, "기간 요약");
            AddField("앱", appCount + "개" + (hiddenInPeriod.Count > 0 ? " (숨김 " + hiddenInPeriod.Count + "개 별도)" : ""));
            AddField("앱 활성 합계", Fmt.Short(rows.Sum(r => r.Active)));   // 요약은 분 단위 (아래 상태 표시줄과 같은 정밀도)
            AddField("PC 켜짐", Fmt.Short(sum.PcOn));
            AddField("실제 사용", Fmt.Short(sum.PcUsed));
            // 아무것도 고르지 않았을 때 비어 보인다는 피드백: 처음·마지막 사용 시각과 많이 쓴 앱 3개
            if (sum.FirstActive < DateTime.MaxValue)
            {
                bool isDay = period == Period.Day;
                AddField("처음 사용", FormatPeriodEdge(sum.FirstActive, sum.From, isDay));
                AddField("마지막 사용", FormatPeriodEdge(sum.LastActive, sum.From, isDay));
            }
            var top = rows.Where(r => r.Key != HiddenKey && !r.Hidden && r.Active > 0).OrderByDescending(r => r.Active).Take(3).ToList();
            if (top.Count > 0)
            {
                AddHeader("많이 쓴 앱");
                foreach (var r in top) AddAppRow(r.Key, Fmt.Short(r.Active));
            }
            // 안내 문구는 앱이 없을 때만: 일 보기에서는 타임라인 때문에 패널이 짧아 맨 아래 문구가 잘렸다 (많이 쓴 앱은 눌러서 고를 수 있어 안내가 없어도 된다)
            else AddNote("목록에서 앱을 고르면 자세한 정보와 시간대별 사용이 표시됩니다.");
        }

        void BuildHiddenDetail()
        {
            var row = rows.FirstOrDefault(r => r.Key == HiddenKey);
            AddTitle(null, "숨긴 앱");
            if (row != null)
            {
                AddField("이 기간 활성", Fmt.Long(row.Active));
                AddField("이 기간 실행", row.Running > 0 ? Fmt.Long(row.Running) : "–");
            }
            AddHeader("숨긴 항목 " + hiddenInPeriod.Count + "개");
            foreach (var k in hiddenInPeriod.OrderByDescending(k => { double v; hiddenActive.TryGetValue(k, out v); return v; }))
            {
                double a; hiddenActive.TryGetValue(k, out a);
                AddField(catalog.DisplayName(k), Fmt.Long(a));
            }
            AddNote("두 번 누르거나 '숨긴 항목 보기'를 켜면 하나씩 볼 수 있습니다. 오른쪽 클릭으로 모두 숨김 해제하거나 기록을 지울 수 있습니다.");
        }

        void BuildAppDetail(string key)
        {
            var row = rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
            bool group = AppCatalog.IsGroup(key);
            var ids = group ? catalog.Members(key) : new List<string> { key };

            // CLI는 활성 시간이 없으므로(터미널 창이 가져감) 실행 기록으로 본다
            bool cli = ids.Count > 0 && ids.TrueForAll(id => id.StartsWith("cli:", StringComparison.OrdinalIgnoreCase));
            char kind = cli ? 'R' : 'A';
            string verb = cli ? "실행" : "활성";

            AddTitle(icons.Get(key, PathOf(key)), catalog.DisplayName(key));
            AddField("원래 이름", group ? "묶음 (" + ids.Count + "개 앱)" : catalog.OriginalName(key));
            if (row != null)
            {
                AddField("이 기간 활성", Fmt.Long(row.Active));
                AddField("이 기간 실행", row.Running > 0 ? Fmt.Long(row.Running) : "–");
                // 주·월·년: 1분 이상 쓴 날 수와 가장 길게 이어서 쓴 날 수 (진행 중인 기간은 오늘까지)
                if (period != Period.Day && !cli)
                {
                    DateTime pFrom, pTo;
                    PeriodRange(out pFrom, out pTo);
                    DateTime end = pTo > DateTime.Today.AddDays(1) ? DateTime.Today.AddDays(1) : pTo;
                    Dictionary<DateTime, double> daily;
                    sum.DailyActive.TryGetValue(key, out daily);
                    int streak;
                    var firstRec = firstRecord;   // 기록을 시작하기 전 날은 세지 않는다
                    if (firstRec != null && firstRec.Value.Date > pFrom) pFrom = firstRec.Value.Date;
                    if (pFrom > end) pFrom = end;
                    int days = UsageReader.DaysUsed(daily, pFrom, end, 60, out streak);
                    AddField("사용한 날", days + "일 (" + (int)Math.Round((end - pFrom).TotalDays) + "일 중)");
                    if (days > 1) AddField("최장 연속", streak + "일");
                }
            }

            // 스팀의 "총 플레이 시간"처럼, 보고 있는 기간과 상관없는 전체·최근 2주 기록 (1회 읽기 + 새로 고침 내 캐시)
            AddHeader("전체 기록");
            DateTime nowT = DateTime.Now, tomorrow = DateTime.Today.AddDays(1);
            AppStatCache st;
            if (!appStatCache.TryGetValue(key, out st))
            {
                // 지난 기간에서 앱 상세(전체 기록·마지막 사용)를 처음 열 때만 1회 저장을 요청해, 방금 닫힌 앱이 "지금 사용 중"으로 남지 않게 한다
                if (recorderAlive && !flushedForView) { recorderAlive = Recorder.RequestFlush(); flushedForView = true; }
                double all, recent; DateTime? last;
                UsageReader.AppStats(dataDir, ids, kind, firstMonth, DateTime.Today.AddDays(-13), tomorrow, nowT, recorderAlive, out all, out recent, out last);
                st = new AppStatCache { All = all, Recent = recent, Last = last };
                appStatCache[key] = st;
            }
            AddField("전체 " + verb, st.All > 0 ? Fmt.Short(st.All) : "–");
            AddField("최근 2주 " + verb, st.Recent > 0 ? Fmt.Short(st.Recent) : "–");

            DateTime first = DateTime.MaxValue;
            foreach (var id in ids) { AppInfo a; if (catalog.Info.TryGetValue(id, out a) && a.FirstSeen > DateTime.MinValue && a.FirstSeen < first) first = a.FirstSeen; }
            if (first < DateTime.MaxValue) AddField("처음 기록", first.ToString("yyyy-MM-dd HH:mm"));
            AddField(cli ? "마지막 실행" : "마지막 사용", st.Last == null ? "–"
                : (st.Last.Value >= nowT.AddMinutes(-1) && recorderAlive ? (cli ? "지금 실행 중" : "지금 사용 중") : st.Last.Value.ToString("yyyy-MM-dd HH:mm")));
            if (ids.Count > 0 && ids.TrueForAll(id => excludedIds.Contains(id)))
                AddNote("앞으로 기록하지 않는 앱입니다. 설정 → 기록 제외에서 다시 기록하게 할 수 있습니다.");
            if (cli) AddNote("터미널 안에서 실행된 프로그램입니다. 사용(활성) 시간은 터미널 창에 쌓이고, 여기에는 실행 시간만 기록됩니다.");

            if (group)
            {
                AddHeader("묶인 앱");
                foreach (var id in ids)
                {
                    double a; rawActive.TryGetValue(id, out a);
                    AddField(catalog.OriginalName(id), Fmt.Long(a));
                }
            }
            else
            {
                string path = PathOf(key);
                if (!string.IsNullOrEmpty(path))
                {
                    // 긴 경로가 단어 중간에서 끊기고 아래가 잘린다는 피드백: 파일 이름만, 전체 경로는 마우스를 올리면
                    var v = AddField("실행 파일", Path.GetFileName(path));
                    detailTip.SetToolTip(v, path);
                    if (File.Exists(path))
                    {
                        var link = new LinkLabel { Text = "파일 위치 열기", AutoSize = true, Margin = new Padding(0, 2, 0, 8), LinkColor = theme.Accent, ActiveLinkColor = theme.Accent, VisitedLinkColor = theme.Accent };
                        link.LinkClicked += (s, e) => { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } };
                        AddRow(new Label(), link);
                    }
                }
                else if (key == AppResolver.DesktopId) AddNote("바탕화면이 맨 앞에 있던 시간입니다.");
            }
        }

        void AddRow(Control left, Control right)
        {
            detail.RowCount++;
            detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            detail.Controls.Add(left, 0, detail.RowCount - 1);
            if (right != null) detail.Controls.Add(right, 1, detail.RowCount - 1);
            else detail.SetColumnSpan(left, 2);
        }

        void AddTitle(Image icon, string text)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            int icoSz = ScalePx(24);
            if (icon != null) panel.Controls.Add(new PictureBox { Image = icon, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(icoSz, icoSz), Margin = new Padding(0, 4, 8, 0) });
            panel.Controls.Add(new Label { Text = text, Font = titleFont, AutoSize = true, ForeColor = theme.Text, MaximumSize = new Size(ScalePx(260), 0) });
            AddRow(panel, null);
        }

        readonly ToolTip detailTip = new ToolTip { AutoPopDelay = 15000 };

        /// <summary>아이콘 + 앱 이름 | 값. 누르면 목록에서 그 앱을 고른다.</summary>
        void AddAppRow(string key, string value)
        {
            int ico = ScalePx(16);
            var left = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 12, 2), Cursor = Cursors.Hand };
            left.Controls.Add(new PictureBox { Image = icons.Get(key, PathOf(key)), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(ico, ico), Margin = new Padding(0, 1, 6, 0), Cursor = Cursors.Hand });
            left.Controls.Add(new Label { Text = NameOf(key), AutoSize = true, ForeColor = theme.Text, Margin = new Padding(0, 1, 0, 0), MaximumSize = new Size(ScalePx(150), 0), Cursor = Cursors.Hand });
            // 값도 같은 줄에 넣고 두 칸을 걸쳐 놓는다 (긴 앱 이름이 왼쪽 칸을 넓혀 다른 줄의 값이 접히지 않게)
            left.Controls.Add(new Label { Text = value, AutoSize = true, ForeColor = theme.Subtle, Margin = new Padding(8, 1, 0, 0), Cursor = Cursors.Hand });
            foreach (Control c in left.Controls) c.Click += (s, e) => SelectKey(key);
            left.Click += (s, e) => SelectKey(key);
            AddRow(left, null);
        }

        Label AddField(string name, string value)
        {
            var l = new Label { Text = name, AutoSize = true, ForeColor = theme.Subtle, Margin = new Padding(0, 3, 12, 3) };
            var v = new Label { Text = value, AutoSize = true, ForeColor = theme.Text, Margin = new Padding(0, 3, 0, 3), MaximumSize = new Size(ScalePx(200), 0) };
            AddRow(l, v);
            return v;
        }

        void AddHeader(string text)
        {
            AddRow(new Label { Text = text, AutoSize = true, Font = boldFont, ForeColor = theme.Text, Margin = new Padding(0, 12, 0, 4) }, null);
        }

        void AddNote(string text)
        {
            AddRow(new Label { Text = text, AutoSize = true, ForeColor = theme.Subtle, Margin = new Padding(0, 12, 0, 0), MaximumSize = new Size(ScalePx(280), 0) }, null);
        }
    }
}

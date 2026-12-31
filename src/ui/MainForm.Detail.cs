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
        List<Control[]> detailRows = new List<Control[]>();   // 지금 보이는 줄 (왼쪽, 오른쪽. 오른쪽이 null이면 두 칸을 걸친 줄)
        List<Control[]> newRows;                              // 만드는 중인 줄

        /// <summary>
        /// 오른쪽 패널을 다시 채운다. 줄을 새로 만든 뒤, 앞에서부터 모양이 같은 줄은 있던 컨트롤에 내용만 옮기고 나머지만 바꾼다:
        /// 앱을 고를 때마다 컨트롤 20여 개의 창을 없애고 새로 만드느라 느렸다.
        /// </summary>
        void ShowDetail(string key)
        {
            newRows = new List<Control[]>();
            if (key == null) BuildPeriodSummary();
            else if (key == HiddenKey) BuildHiddenDetail();
            else BuildAppDetail(key);

            bool sameKey = string.Equals(key, lastDetailKey, StringComparison.OrdinalIgnoreCase);
            lastDetailKey = key;
            int keep = 0;
            while (keep < newRows.Count && keep < detailRows.Count && SameShape(detailRows[keep], newRows[keep])) keep++;
            if (keep == newRows.Count && keep == detailRows.Count) PutRows(keep, sameKey);
            else Redraw.Run(detail, () => PutRows(keep, sameKey));   // 줄이 늘거나 주는 동안은 그리지 않고 한 번에
        }

        void PutRows(int keep, bool sameKey)
        {
            int savedY = sameKey ? -detail.AutoScrollPosition.Y : 0;
            detail.SuspendLayout();
            detail.AutoScrollPosition = Point.Empty;
            for (int i = 0; i < keep; i++)
            {
                for (int c = 0; c < 2; c++)
                    if (newRows[i][c] != null) { CopyContent(newRows[i][c], detailRows[i][c]); newRows[i][c].Dispose(); }
                newRows[i] = detailRows[i];
            }
            for (int i = keep; i < detailRows.Count; i++)
                foreach (var c in detailRows[i]) if (c != null) { detailTip.SetToolTip(c, null); c.Dispose(); }
            while (detail.RowStyles.Count > keep) detail.RowStyles.RemoveAt(detail.RowStyles.Count - 1);
            detail.RowCount = newRows.Count + 1;
            for (int i = keep; i < newRows.Count; i++)
            {
                detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                Control left = newRows[i][0], right = newRows[i][1];
                detail.Controls.Add(left, 0, i);
                if (right != null) { detail.Controls.Add(right, 1, i); detailTip.SetToolTip(right, right.AccessibleDescription); }
                else detail.SetColumnSpan(left, 2);
            }
            // 표의 스크롤 범위에는 위아래 여백이 들어가지 않아 맨 아래 줄이 잘렸다: 그만큼의 빈 줄을 끝에 둔다
            detail.RowStyles.Add(new RowStyle(SizeType.Absolute, detail.Padding.Vertical));
            detailRows = newRows;
            detail.ResumeLayout(true);
            // 스크롤 범위는 배치하기 전의 높이로 정해지고, 막대가 생기거나 없어지면 폭이 바뀌어 높이도 달라진다. 그대로일 때까지 되풀이한다:
            // 그러지 않으면 아래쪽이 끝까지 스크롤되지 않거나 필요 없는 스크롤 막대가 남는다
            Size range = Size.Empty;
            for (int i = 0; i < 4 && range != detail.DisplayRectangle.Size; i++) { range = detail.DisplayRectangle.Size; detail.PerformLayout(); }
            if (savedY > 0) detail.AutoScrollPosition = new Point(0, savedY);
        }

        static bool SameShape(Control[] a, Control[] b)
        {
            return SameShape(a[0], b[0]) && (a[1] == null) == (b[1] == null) && (a[1] == null || SameShape(a[1], b[1]));
        }

        static bool SameShape(Control a, Control b)
        {
            if (a.GetType() != b.GetType() || a.Controls.Count != b.Controls.Count) return false;
            for (int i = 0; i < a.Controls.Count; i++) if (!SameShape(a.Controls[i], b.Controls[i])) return false;
            return true;
        }

        /// <summary>내용과 모양을 옮긴다. 눌렀을 때 할 일은 Tag에 있어 함께 옮겨진다 (OnDetailClick).</summary>
        void CopyContent(Control from, Control to)
        {
            to.Text = from.Text;
            // 따로 정한 글꼴(제목·소제목)만 옮기고 나머지는 창 글꼴을 물려받게 둔다: 배율이 다른 모니터로 옮기면 창 글꼴이 바뀐다
            if (to is Label) to.Font = from.Font.Equals(DefaultFont) ? null : from.Font;
            to.ForeColor = from.ForeColor;
            to.ResetBackColor();   // 창을 연 채 테마를 바꾸면 Themer가 칸마다 바탕색을 칠해 둔다
            to.Margin = from.Margin;
            to.MaximumSize = from.MaximumSize;
            to.Cursor = from.Cursor;
            to.Tag = from.Tag;
            if (to.AccessibleDescription != from.AccessibleDescription)
            {
                to.AccessibleDescription = from.AccessibleDescription;
                detailTip.SetToolTip(to, from.AccessibleDescription);
            }
            var picture = to as PictureBox;
            if (picture != null)
            {
                picture.Image = ((PictureBox)from).Image;
                picture.Size = from.Size;
                picture.Visible = picture.Image != null;
            }
            for (int i = 0; i < from.Controls.Count; i++) CopyContent(from.Controls[i], to.Controls[i]);
        }

        static void OnDetailClick(object sender, EventArgs e)
        {
            var action = ((Control)sender).Tag as Action;
            if (action != null) action();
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
                    double a; sum.AppActive.TryGetValue(id, out a);
                    AddField(catalog.OriginalName(id), Fmt.Long(a));
                }
            }
            else
            {
                string path = PathOf(key);
                if (!string.IsNullOrEmpty(path))
                {
                    // 긴 경로가 단어 중간에서 끊기고 아래가 잘린다는 피드백: 파일 이름만, 전체 경로는 마우스를 올리면
                    AddField("실행 파일", Path.GetFileName(path)).AccessibleDescription = path;   // 도움말로도 보인다 (PutRows)
                    if (File.Exists(path))
                    {
                        var link = new LinkLabel { Text = "파일 위치 열기", AutoSize = true, Margin = new Padding(0, 2, 0, 8), LinkColor = theme.Accent, ActiveLinkColor = theme.Accent, VisitedLinkColor = theme.Accent };
                        link.Tag = (Action)(() => { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } });
                        link.LinkClicked += OnDetailClick;
                        AddRow(new Label(), link);
                    }
                }
                else if (key == AppResolver.DesktopId) AddNote("바탕화면이 맨 앞에 있던 시간입니다.");
            }
        }

        void AddRow(Control left, Control right) { newRows.Add(new[] { left, right }); }

        /// <summary>글자 하나. 앱 이름의 &를 단축키 표시로 읽어 지우지 않게 한다.</summary>
        static Label NewLabel(string text, Color color, Padding margin, int maxWidth = 0)
        {
            return new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = color, Margin = margin, MaximumSize = new Size(maxWidth, 0) };
        }

        void AddTitle(Image icon, string text)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            int icoSz = ScalePx(24);
            // 아이콘이 없어도 자리는 만들어 둔다: 요약과 앱 상세의 제목 줄이 같은 모양이어야 다시 쓴다
            panel.Controls.Add(new PictureBox { Image = icon, Visible = icon != null, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(icoSz, icoSz), Margin = new Padding(0, 4, 8, 0) });
            var title = NewLabel(text, theme.Text, new Padding(3, 0, 3, 0), ScalePx(260));
            title.Font = titleFont;
            panel.Controls.Add(title);
            AddRow(panel, null);
        }

        readonly ToolTip detailTip = new ToolTip { AutoPopDelay = 15000 };

        /// <summary>아이콘 + 앱 이름 | 값. 누르면 목록에서 그 앱을 고른다.</summary>
        void AddAppRow(string key, string value)
        {
            int ico = ScalePx(16);
            var left = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 12, 2) };
            left.Controls.Add(new PictureBox { Image = icons.Get(key, PathOf(key)), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(ico, ico), Margin = new Padding(0, 1, 6, 0) });
            left.Controls.Add(NewLabel(NameOf(key), theme.Text, new Padding(0, 1, 0, 0), ScalePx(150)));
            // 값도 같은 줄에 넣고 두 칸을 걸쳐 놓는다 (긴 앱 이름이 왼쪽 칸을 넓혀 다른 줄의 값이 접히지 않게)
            left.Controls.Add(NewLabel(value, theme.Subtle, new Padding(8, 1, 0, 0)));
            Action pick = () => SelectKey(key);
            foreach (var c in new Control[] { left, left.Controls[0], left.Controls[1], left.Controls[2] }) { c.Cursor = Cursors.Hand; c.Tag = pick; c.Click += OnDetailClick; }
            AddRow(left, null);
        }

        Label AddField(string name, string value)
        {
            var v = NewLabel(value, theme.Text, new Padding(0, 3, 0, 3), ScalePx(200));
            AddRow(NewLabel(name, theme.Subtle, new Padding(0, 3, 12, 3)), v);
            return v;
        }

        void AddHeader(string text)
        {
            var header = NewLabel(text, theme.Text, new Padding(0, 12, 0, 4));
            header.Font = boldFont;
            AddRow(header, null);
        }

        void AddNote(string text) { AddRow(NewLabel(text, theme.Subtle, new Padding(0, 12, 0, 0), ScalePx(280)), null); }
    }
}

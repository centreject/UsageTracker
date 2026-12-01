using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>통계 창: 기간 계산과 기록 읽기·목록 채우기.</summary>
    partial class MainForm
    {

        void PeriodRange(out DateTime from, out DateTime to)
        {
            switch (period)
            {
                case Period.Week:
                    int diff = ((int)anchor.DayOfWeek + 6) % 7;   // 월요일 시작
                    from = anchor.Date.AddDays(-diff); to = from.AddDays(7); break;
                case Period.Month:
                    from = new DateTime(anchor.Year, anchor.Month, 1); to = from.AddMonths(1); break;
                case Period.Year:
                    from = new DateTime(anchor.Year, 1, 1); to = from.AddYears(1); break;
                default:
                    from = anchor.Date; to = from.AddDays(1); break;
            }
        }

        bool IsCurrentPeriod()
        {
            DateTime from, to;
            PeriodRange(out from, out to);
            return DateTime.Now >= from && DateTime.Now < to;
        }

        void MovePeriod(int dir)
        {
            switch (period)
            {
                case Period.Week: anchor = anchor.AddDays(7 * dir); break;
                case Period.Month: anchor = anchor.AddMonths(dir); break;
                case Period.Year: anchor = anchor.AddYears(dir); break;
                default: anchor = anchor.AddDays(dir); break;
            }
            if (anchor > DateTime.Today) anchor = DateTime.Today;
            RefreshData();
        }

        string PeriodText(DateTime from, DateTime to)
        {
            var ko = CultureInfo.GetCultureInfo("ko-KR");
            switch (period)
            {
                case Period.Week:
                    var last = to.AddDays(-1);
                    string end = last.Month == from.Month ? last.Day + "일" : last.Month + "월 " + last.Day + "일";
                    return from.ToString("yyyy년 M월 d일", ko) + " – " + end;
                case Period.Month: return from.ToString("yyyy년 M월", ko);
                case Period.Year: return from.ToString("yyyy년", ko);
                default:
                    return from.ToString("yyyy년 M월 d일 (ddd)", ko) + (from == DateTime.Today ? " · 오늘" : "");
            }
        }

        readonly Dictionary<Period, int> periodWidth = new Dictionary<Period, int>();

        /// <summary>그 기간 종류에서 나올 수 있는 가장 긴 글자의 너비 (배율이 바뀌면 OnDpiRescale에서 비운다).</summary>
        int PeriodLabelWidth()
        {
            int w;
            if (periodWidth.TryGetValue(period, out w)) return w;
            string[] samples;
            switch (period)
            {
                case Period.Week: samples = new[] { "8888년 88월 88일 – 88월 88일" }; break;
                case Period.Month: samples = new[] { "8888년 88월" }; break;
                case Period.Year: samples = new[] { "8888년" }; break;
                default: samples = "월화수목금토일".Select(d => "8888년 88월 88일 (" + d + ") · 오늘").ToArray(); break;
            }
            foreach (var s in samples) w = Math.Max(w, TextRenderer.MeasureText(s, periodLabel.Font).Width);
            w += 4;
            periodWidth[period] = w;
            return w;
        }

        // ---------- 데이터 ----------

        /// <summary>숨긴 앱을 모은 한 줄의 키.</summary>
        const string HiddenKey = "::hidden";
        sealed class AppStatCache { public double All, Recent; public DateTime? Last; }
        readonly Dictionary<string, AppStatCache> appStatCache = new Dictionary<string, AppStatCache>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, double> hiddenActive = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        List<string> hiddenInPeriod = new List<string>();
        int appCount;

        string ViewKey(string appId)
        {
            string k = catalog.KeyOf(appId);
            return !showHidden && catalog.IsHidden(k) ? HiddenKey : k;
        }

        string NameOf(string key)
        {
            return key == HiddenKey ? "숨긴 앱 (" + hiddenInPeriod.Count + "개)" : catalog.DisplayName(key);
        }

        /// <summary>
        /// 앱 색: 아이콘의 주된 색에 가장 가까운 팔레트 색 (노란 아이콘이면 노랑). 날짜·기간이 바뀌어도 같은 앱은 같은 색.
        /// 아이콘이 무채색이면 예전처럼 앱마다 정한 색. 아이콘 색이 같은 앱끼리는 색이 겹칠 수 있어 타임라인에 아이콘을 함께 그린다.
        /// </summary>
        Color ColorOf(string key)
        {
            if (key == HiddenKey) return theme.Subtle;
            if (AppCatalog.IsGroup(key))
            {
                // 묶음은 가장 먼저 기록된 앱의 색
                string first = null; int best = int.MaxValue;
                foreach (var m in catalog.Members(key)) { int s = catalog.SlotOf(m); if (s < best) { best = s; first = m; } }
                if (first != null) key = first;
            }
            int idx;
            if (colorIndex == null) BuildColorIndex();
            return colorIndex.TryGetValue(key, out idx) ? theme.Palette[idx] : theme.SlotColor(catalog.SlotOf(key));
        }

        // 팔레트 번호만 기억한다 (고정 기준 팔레트로 배정해 다크·라이트 테마가 바뀌어도 같은 번호의 색). 새 앱이 생길 때만 다시 정한다.
        Dictionary<string, int> colorIndex;
        DateTime? firstMonth, firstRecord;

        bool NeedsColorRebuild()
        {
            if (colorIndex == null || colorIndex.Count != catalog.Info.Count) return true;
            foreach (var id in catalog.Info.Keys) if (!colorIndex.ContainsKey(id)) return true;
            return false;
        }

        /// <summary>
        /// 앱마다 고정 색을 정한다. 처음 기록된 순서대로, 아직 덜 쓰인 팔레트 색 중 아이콘의 주된 색에 가장 가까운 것을 준다.
        /// 그래서 먼저 기록된 앱들끼리는 색이 겹치지 않고(팔레트 8색), 노란 아이콘은 되도록 노랑을 받는다.
        /// 순서가 기록 순서라 날짜·기간이 바뀌어도 같은 앱은 같은 색. 무채색 아이콘은 가장 덜 쓰인 색을 차례로.
        /// </summary>
        void BuildColorIndex()
        {
            colorIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var palette = Theme.ReferencePalette;
            var uses = new int[palette.Length];
            foreach (var id in catalog.Info.Keys.OrderBy(k => catalog.SlotOf(k)))
            {
                double hue = icons.DominantHue(id, PathOf(id));
                int least = uses.Min(), best = -1; double bestD = double.MaxValue;
                for (int i = 0; i < palette.Length; i++)
                {
                    if (uses[i] != least) continue;
                    double d = double.IsNaN(hue) ? i : HueDistance(hue, palette[i].GetHue());
                    if (d < bestD) { bestD = d; best = i; }
                }
                uses[best]++;
                colorIndex[id] = best;
            }
        }

        static double HueDistance(double a, double b)
        {
            double d = Math.Abs(a - b) % 360;
            return d > 180 ? 360 - d : d;
        }

        /// <summary>선택에 "숨긴 앱" 줄이 있으면 그 안의 숨긴 항목들로 펼친다.</summary>
        List<string> Expand(List<string> keys)
        {
            var l = new List<string>();
            foreach (var k in keys) { if (k == HiddenKey) l.AddRange(hiddenInPeriod); else l.Add(k); }
            return l.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        void RefreshData()
        {
            DateTime from, to;
            PeriodRange(out from, out to);
            periodLabel.Text = PeriodText(from, to);
            // 기간 종류마다 가장 긴 글자에 맞춘 고정 너비: 앞뒤로 넘길 때 ◀ ▶ 버튼이 움직이지 않게
            periodLabel.Size = new Size(Math.Max(PeriodLabelWidth(), TextRenderer.MeasureText(periodLabel.Text, periodLabel.Font).Width + 4), prevBtn.Height);
            nextBtn.Enabled = to <= DateTime.Today;
            todayBtn.Enabled = !IsCurrentPeriod();

            var now = DateTime.Now;
            // 지금이 들어 있는 기간을 볼 때만 기록 모드에 저장을 요청한다 (방금 쓴 시간까지 보이게).
            // 지난 기간은 이미 파일에 있으므로 실행 중인지만 본다: ◀로 넘길 때마다 디스크에 쓰지 않게
            recorderAlive = to > now ? Recorder.RequestFlush() : Recorder.IsRunning();
            appStatCache.Clear();
            catalog = new AppCatalog(dataDir);
            if (NeedsColorRebuild()) colorIndex = null;
            firstMonth = UsageReader.FirstMonth(dataDir);
            firstRecord = UsageReader.FirstRecord(dataDir, firstMonth);
            excludedIds = new HashSet<string>(new Settings(dataDir).Exclude, StringComparer.OrdinalIgnoreCase);
            List<RawSeg> segs;
            bool readFailed = false;
            try { segs = UsageReader.Read(dataDir, from, to, now, recorderAlive); }
            catch (Exception ex) { segs = new List<RawSeg>(); readFailed = true; status.Text = "기록을 읽지 못했습니다: " + ex.Message; }
            // 한 번의 순회로 원시 앱 활성 시간과 숨긴 항목 목록·활성을 모으고, Summarize는 1회만 호출한다.
            rawActive = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            hiddenActive = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var hiddenSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in segs)
            {
                if (s.Kind != 'A' && s.Kind != 'R') continue;
                string k = catalog.KeyOf(s.AppId);
                bool isHidden = catalog.IsHidden(k);
                if (isHidden) hiddenSet.Add(k);
                if (s.Kind == 'A')
                {
                    double v; rawActive.TryGetValue(s.AppId, out v); rawActive[s.AppId] = v + s.Seconds;
                    if (isHidden) { hiddenActive.TryGetValue(k, out v); hiddenActive[k] = v + s.Seconds; }
                }
            }
            hiddenInPeriod = hiddenSet.ToList();
            bool isDay = period == Period.Day;
            // 숨긴 항목은 "숨긴 앱" 한 줄로 모은다 ("숨긴 항목 보기"를 켜면 하나씩 흐리게).
            // 전체 합계·비율·그래프에는 숨긴 항목도 포함한다.
            Func<string, string> sumKey = (showHidden || hiddenInPeriod.Count == 0) ? (Func<string, string>)catalog.KeyOf : ViewKey;
            sum = UsageReader.Summarize(segs, sumKey, from, to, isDay);

            var keys = new HashSet<string>(sum.Active.Keys, StringComparer.OrdinalIgnoreCase);
            keys.UnionWith(sum.Running.Keys);
            double total = 0;
            rows = new List<Row>();
            foreach (var k in keys)
            {
                double a, r;
                sum.Active.TryGetValue(k, out a);
                sum.Running.TryGetValue(k, out r);
                bool hidden = k == HiddenKey || catalog.IsHidden(k);
                rows.Add(new Row { Key = k, Name = NameOf(k), Active = a, Running = r, Hidden = hidden, Favorite = k != HiddenKey && catalog.IsFavorite(k) });
                total += a;
            }
            foreach (var row in rows) row.Ratio = total > 0 ? row.Active / total : 0;

            Populate(SelectedKeys());

            timeline.Visible = isDay;
            undoBtn.Visible = isDay;
            undoBtn.Enabled = timeline.CanUndo;
            hourly.BarsClickable = isDay;   // 일 보기: 시간대 막대를 누르면 위 타임라인을 그 1시간으로 확대
            // 일 보기는 위 타임라인이 이미 자세하므로 시간대 그래프를 낮게 (목록 자리를 넓게)
            if (rootLayout != null && rootLayout.RowStyles.Count > 3) rootLayout.RowStyles[3].Height = ScalePx(isDay ? 130 : 200);
            if (isDay) timeline.SetData(from, sum.ActiveSegments, NameOf);

            appCount = keys.Count - (keys.Contains(HiddenKey) ? 1 : 0) - (showHidden ? hiddenInPeriod.Count : 0);   // 숨기지 않은 앱 수
            summary.Text = "PC 켜짐 " + Fmt.Short(sum.PcOn) + "   ·   실제 사용 " + Fmt.Short(sum.PcUsed)
                + "   ·   앱 활성 합계 " + Fmt.Short(total) + "   ·   앱 " + appCount + "개"
                + (hiddenInPeriod.Count > 0 ? "   ·   숨김 " + hiddenInPeriod.Count + "개" : "");
            if (!readFailed)
                status.Text = recorderAlive ? "● 기록 중 · " + now.ToString("HH:mm") + " 기준" : "○ 기록 꺼짐";
            warnBand.Visible = !recorderAlive;   // 꺼져 있으면 위쪽 경고 띠에 [기록 시작]
            int errors = TodayErrorCount();
            errorLink.Visible = errors > 0;
            errorLink.Text = "오류 " + errors + "건";
            OnSelection();
        }

        void Populate(List<string> keep)
        {
            var keepSet = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            Comparison<Row> cmp;
            switch (sortCol)
            {
                case 0: cmp = (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                case 2: cmp = (a, b) => a.Running.CompareTo(b.Running); break;
                case 3: cmp = (a, b) => a.Ratio.CompareTo(b.Ratio); break;
                default: cmp = (a, b) => a.Active.CompareTo(b.Active); break;
            }
            rows.Sort((a, b) =>
            {
                int c = sortAsc ? cmp(a, b) : cmp(b, a);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });

            maxRatio = rows.Count == 0 ? 0 : rows.Max(r => r.Ratio);   // 비율 막대는 가장 많이 쓴 앱을 꽉 찬 길이로
            var shown = new List<Row>();
            foreach (var r in rows)
            {
                if (favOnly && !r.Favorite) continue;   // 보기만 거른다 (합계·비율은 그대로)
                if (search.Length > 0 && !Matches(r)) continue;
                shown.Add(r);
            }

            list.BeginUpdate();
            // 줄과 순서가 그대로면(1분마다 시간만 바뀌는 새로 고침) 글자만 고친다: 지우고 다시 넣으면 목록이 깜빡이고 선택도 풀렸다 다시 잡힌다
            bool sameRows = list.Items.Count == shown.Count;
            for (int i = 0; sameRows && i < shown.Count; i++)
                sameRows = string.Equals(((Row)list.Items[i].Tag).Key, shown[i].Key, StringComparison.OrdinalIgnoreCase);
            if (!sameRows) list.Items.Clear();
            for (int i = 0; i < shown.Count; i++)
            {
                var r = shown[i];
                string name = r.Hidden && r.Key != HiddenKey ? r.Name + " (숨김)" : r.Name;
                string active = r.Active > 0 ? Fmt.Short(r.Active) : "–";
                string running = r.Running > 0 ? Fmt.Short(r.Running) : "–";
                string ratio = r.Active > 0 ? Fmt.Pct(r.Ratio) : "–";
                Color fore = r.Hidden ? theme.Subtle : list.ForeColor;
                if (sameRows)
                {
                    var item = list.Items[i];
                    item.Tag = r;
                    if (item.Text != name) item.Text = name;
                    if (item.ForeColor != fore) item.ForeColor = fore;
                    if (item.SubItems[1].Text != active) item.SubItems[1].Text = active;
                    if (item.SubItems[2].Text != running) item.SubItems[2].Text = running;
                    if (item.SubItems[3].Text != ratio) item.SubItems[3].Text = ratio;
                    bool sel = keepSet.Contains(r.Key);
                    if (item.Selected != sel) item.Selected = sel;
                    continue;
                }
                if (!images.Images.ContainsKey(r.Key))
                    images.Images.Add(r.Key, icons.Get(r.Key, PathOf(r.Key)));
                var added = new ListViewItem(name, r.Key) { Tag = r };
                if (r.Hidden) added.ForeColor = theme.Subtle;
                added.SubItems.Add(active);
                added.SubItems.Add(running);
                added.SubItems.Add(ratio);
                list.Items.Add(added);
                if (keepSet.Contains(r.Key)) added.Selected = true;
            }
            list.EndUpdate();
            if (sameRows) list.Invalidate();   // 비율 막대(직접 그림)는 글자가 같아도 길이가 바뀔 수 있다
            SortArrow.RepaintHeader(list);
            FitNameColumn();
            FitNameColumnLater();
        }

        void SortBy(int col)
        {
            if (col == sortCol) sortAsc = !sortAsc;
            else { sortCol = col; sortAsc = col == 0; }   // 이름은 가나다순, 시간은 큰 것부터
            Populate(SelectedKeys());
        }

        string SelectedKey()
        {
            return list.SelectedItems.Count > 0 ? ((Row)list.SelectedItems[0].Tag).Key : null;
        }

        void SelectKey(string key)
        {
            foreach (ListViewItem item in list.Items)
            {
                bool match = string.Equals(((Row)item.Tag).Key, key, StringComparison.OrdinalIgnoreCase);
                item.Selected = match;
                if (match) { item.EnsureVisible(); item.Focused = true; }
            }
            list.Focus();
        }

        string PathOf(string key)
        {
            if (AppCatalog.IsGroup(key))
            {
                var m = catalog.Members(key);
                return m.Count > 0 ? PathOf(m[0]) : null;
            }
            AppInfo a;
            return catalog.Info.TryGetValue(key, out a) ? a.Path : null;
        }
    }
}

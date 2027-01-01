using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>통계 창: 기간 계산과 기록 읽기·목록 채우기.</summary>
    partial class MainForm
    {

        void PeriodRange(out DateTime from, out DateTime to) { PeriodCalc.Range(period, anchor, out from, out to); }
        bool IsCurrentPeriod() { return PeriodCalc.IsCurrent(period, anchor, DateTime.Now); }
        void MovePeriod(int dir) { anchor = PeriodCalc.Move(period, anchor, dir, DateTime.Today); RefreshData(); }
        string PeriodText(DateTime from, DateTime to) { return PeriodCalc.Text(period, from, to, DateTime.Today); }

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
        bool flushedForView;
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

        readonly AppColorIndex colorIndex = new AppColorIndex();
        DateTime? firstMonth, firstRecord;

        /// <summary>앱 색: 아이콘 주된 색 기반 고정 팔레트 색.</summary>
        Color ColorOf(string key)
        {
            return colorIndex.ColorOf(key, HiddenKey, catalog, theme, id => icons.DominantHue(id, PathOf(id)));
        }

        /// <summary>선택에 "숨긴 앱" 줄이 있으면 그 안의 숨긴 항목들로 펼친다.</summary>
        List<string> Expand(List<string> keys)
        {
            var l = new List<string>();
            foreach (var k in keys) { if (k == HiddenKey) l.AddRange(hiddenInPeriod); else l.Add(k); }
            return l.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// 지금이 든 기간을 보고 있으면 다시 읽는다 (1분마다, 창이 다시 앞으로 올 때).
        /// 연 채로 날짜가 바뀌었으면 "오늘"을 보던 창은 새 오늘로 넘어간다.
        /// </summary>
        void RefreshIfCurrent()
        {
            if (inDialog || uninstalled) return;
            refreshSkipped = false;
            TimeZoneInfo.ClearCachedData();   // 연 채로 Windows 시간대를 바꿔도 기록 프로그램과 같은 시각으로 (RealEnv.Now)
            bool newDay = DateTime.Today != todaySeen;
            if (newDay && anchor == todaySeen) anchor = DateTime.Today;
            todaySeen = DateTime.Today;
            if (newDay || IsCurrentPeriod()) RefreshData();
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
            flushedForView = to > now && recorderAlive;
            bool read = procMode ? RefreshProcesses(from, to, now) : RefreshUsage(from, to, now);
            if (read) status.Text = recorderAlive ? "● 기록 중 · " + now.ToString("HH:mm") + " 기준" : "○ 기록 꺼짐";
            warnBand.Visible = !recorderAlive;   // 꺼져 있으면 위쪽 경고 띠에 [기록 시작]
            int errors = TodayErrorCount();
            errorLink.Visible = errors > 0;
            errorLink.Text = "오류 " + errors + "건";
            if (!procMode) OnSelection();
        }

        /// <summary>프로세스 탭을 다시 읽는다. 읽지 못했으면 이유를 상태 줄에 적고 false.</summary>
        bool RefreshProcesses(DateTime from, DateTime to, DateTime now)
        {
            try { proc.RefreshData(period, from, to, now, recorderAlive); }
            catch (Exception ex) { ErrorLog.Write("proc-view", ex); status.Text = "프로세스 기록을 읽지 못했습니다: " + ex.Message; return false; }
            summary.Text = proc.Summary;
            return true;
        }

        /// <summary>"기록 켜기": 설정을 저장하고 기록 프로그램에 알린다. 처음 한 번의 기록은 바로 남는다.</summary>
        void TurnOnProcesses()
        {
            var s = new Settings(dataDir) { ProcMonitor = true };
            if (!Save(s.Save)) return;
            Recorder.Send(Tray.CmdReloadSettings);
            RefreshData();
        }

        /// <summary>사용 시간 탭을 다시 읽는다. 읽지 못했으면 이유를 상태 줄에 적고 false.</summary>
        bool RefreshUsage(DateTime from, DateTime to, DateTime now)
        {
            appStatCache.Clear();
            catalog = new AppCatalog(dataDir);
            colorIndex.Sync(catalog);
            firstMonth = UsageReader.FirstMonth(dataDir);
            firstRecord = UsageReader.FirstRecord(dataDir, firstMonth);
            excludedIds = new HashSet<string>(new Settings(dataDir).Exclude, StringComparer.OrdinalIgnoreCase);
            List<RawSeg> segs;
            bool readFailed = false;
            try { segs = UsageReader.Read(dataDir, from, to, now, recorderAlive); }
            catch (Exception ex) { segs = new List<RawSeg>(); readFailed = true; status.Text = "기록을 읽지 못했습니다: " + ex.Message; }
            bool isDay = period == Period.Day;
            // 숨긴 항목은 "숨긴 앱" 한 줄로 모은다 ("숨긴 항목 보기"를 켜면 하나씩 흐리게).
            // 전체 합계·비율·그래프에는 숨긴 항목도 포함한다.
            sum = UsageReader.Summarize(segs, ViewKey, from, to, isDay);
            hiddenActive = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in sum.AppActive)
            {
                string k = catalog.KeyOf(kv.Key);
                if (!catalog.IsHidden(k)) continue;
                double v; hiddenActive.TryGetValue(k, out v); hiddenActive[k] = v + kv.Value;
            }
            hiddenInPeriod = hiddenActive.Keys.ToList();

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
            return !readFailed;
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

            suppressSelect = true;
            list.BeginUpdate();
            bool sameRows = list.Items.Count == shown.Count;
            try
            {
                // 줄과 순서가 그대로면(1분마다 시간만 바뀌는 새로 고침) 글자만 고친다: 지우고 다시 넣으면 목록이 깜빡이고 선택도 풀렸다 다시 잡힌다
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
                    var added = new ListViewItem(name) { Tag = r };
                    if (r.Hidden) added.ForeColor = theme.Subtle;
                    added.SubItems.Add(active);
                    added.SubItems.Add(running);
                    added.SubItems.Add(ratio);
                    list.Items.Add(added);
                    if (keepSet.Contains(r.Key)) added.Selected = true;
                }
            }
            finally
            {
                list.EndUpdate();
                suppressSelect = false;
            }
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

        /// <summary>검색·즐겨찾기만: 목록만 거른다. 고른 앱이 바뀌었을 때만(목록에서 빠짐) 상세·그래프도 고친다.</summary>
        void FilterList()
        {
            string before = SelectedKey();
            Populate(SelectedKeys());
            if (SelectedKey() != before) OnSelection();
        }

        bool selectionPending;

        /// <summary>다른 줄을 고르면 앞 줄이 풀릴 때와 새 줄이 골라질 때 두 번 알려 온다. 모아서 마지막 상태로 한 번만 고친다.</summary>
        void OnSelectionLater()
        {
            if (selectionPending) return;
            selectionPending = true;
            BeginInvoke((Action)(() => { selectionPending = false; if (!IsDisposed) OnSelection(); }));
        }

        string SelectedKey()
        {
            return list.SelectedItems.Count > 0 ? ((Row)list.SelectedItems[0].Tag).Key : null;
        }

        void SelectKey(string key)
        {
            suppressSelect = true;
            list.BeginUpdate();
            try
            {
                foreach (ListViewItem item in list.Items)
                {
                    bool match = string.Equals(((Row)item.Tag).Key, key, StringComparison.OrdinalIgnoreCase);
                    if (item.Selected != match) item.Selected = match;
                    if (match) { item.EnsureVisible(); item.Focused = true; }
                }
            }
            finally
            {
                list.EndUpdate();
                suppressSelect = false;
            }
            OnSelection();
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

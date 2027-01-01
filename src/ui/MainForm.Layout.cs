using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>통계 창: 컨트롤 배치와 이벤트 연결.</summary>
    partial class MainForm
    {
        TableLayoutPanel usageFilters;      // 사용 시간 탭의 검색·필터 줄

        void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(12, 8, 12, 8), BackColor = theme.Back };
            rootLayout = root;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 창 폭을 넘지 않게
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, ScalePx(200)));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));       // 프로세스 탭 (SwitchView)
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);
            BuildViewTabs();

            BuildTopBar(root);
            BuildTimeline(root);
            BuildListAndDetail(root);
            BuildCharts(root);
            BuildBottomBar(root);
        }

        /// <summary>창 맨 위: 사용 시간 | 프로세스.</summary>
        void BuildViewTabs()
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = false, Height = ScalePx(36), Padding = new Padding(ScalePx(8), 0, 0, 0), BackColor = theme.Back };
            usageTab.Text = "사용 시간";
            procTab.Text = "프로세스";
            usageTab.Checked = true;
            foreach (var t in new[] { usageTab, procTab })
            {
                t.Size = new Size(TextRenderer.MeasureText(t.Text, boldFont).Width + ScalePx(24), ScalePx(34));
                t.Margin = new Padding(0, 0, ScalePx(4), 0);
                bar.Controls.Add(t);
            }
            procTab.CheckedChanged += (s, e) => SwitchView(procTab.Checked);
            Controls.Add(bar);
        }

        /// <summary>사용 시간 탭과 프로세스 탭을 바꾼다. 보던 기간은 그대로 두되, 프로세스에는 년 보기가 없어 월로 바꿔 보이고 돌아오면 되돌린다.</summary>
        void SwitchView(bool toProc)
        {
            procMode = toProc;
            SuspendLayout();
            if (toProc && proc == null)
            {
                proc = new ProcessView(dataDir, theme, titleFont, boldFont);
                rootLayout.Controls.Add(proc, 0, 4);
                proc.Build();
                proc.SetListFont(listFont, listBoldFont, images);
                proc.TurnOn += TurnOnProcesses;
                proc.SummaryChanged += () => { if (procMode) summary.Text = proc.Summary; };
                Themer.Apply(proc, theme);
            }
            usageFilters.Visible = timeline.Visible = split.Visible = charts.Visible = !toProc;
            if (proc != null) proc.Visible = toProc;
            rootLayout.RowStyles[2] = toProc ? new RowStyle(SizeType.Absolute, 0) : new RowStyle(SizeType.Percent, 100);
            rootLayout.RowStyles[4] = toProc ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, 0);
            if (toProc) rootLayout.RowStyles[3].Height = 0;
            bool was = loading;
            loading = true;
            try
            {
                if (toProc && period == Period.Year) { yearBeforeProc = true; tabs[(int)Period.Month].Checked = true; }
                else if (!toProc && yearBeforeProc) { yearBeforeProc = false; if (period == Period.Month) tabs[(int)Period.Year].Checked = true; }
            }
            finally { loading = was; }
            tabs[(int)Period.Year].Visible = !toProc;
            ResumeLayout(true);
            if (!loading) RefreshData();
        }

        void BuildTopBar(TableLayoutPanel root)
        {
            var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 3, Margin = new Padding(0, 0, 0, 6) };
            var filterBar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0), Dock = DockStyle.Fill };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var tabBar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            string[] names = { "일", "주", "월", "년" };
            for (int i = 0; i < 4; i++)
            {
                var rb = new RadioButton
                {
                    Text = names[i], Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter,
                    Size = new Size(ScalePx(52), ScalePx(30)), Margin = new Padding(0, 0, 4, 0), Tag = (Period)i, Checked = i == 0, Cursor = Cursors.Hand
                };
                rb.FlatAppearance.BorderColor = theme.Border;
                rb.FlatAppearance.CheckedBackColor = theme.Accent;
                rb.CheckedChanged += (s, e) =>
                {
                    var r = (RadioButton)s;
                    r.ForeColor = r.Checked ? Color.White : theme.Text;
                    r.FlatAppearance.MouseOverBackColor = r.Checked ? theme.Accent : theme.Track;
                    if (r.Checked) { period = (Period)r.Tag; if (!loading) RefreshData(); }
                };
                rb.ForeColor = rb.Checked ? Color.White : theme.Text;
                tabs[i] = rb;
                tabBar.Controls.Add(rb);
            }
            showHiddenBox.Text = "숨긴 항목 보기";
            showHiddenBox.AutoSize = true;
            showHiddenBox.Margin = new Padding(14, 7, 0, 0);
            showHiddenBox.CheckedChanged += (s, e) => { showHidden = showHiddenBox.Checked; if (!loading) RefreshData(); };
            filterBar.Controls.Add(showHiddenBox);
            favOnlyBox.Text = "★ 즐겨찾기만";
            favOnlyBox.AutoSize = true;
            favOnlyBox.Margin = new Padding(12, 7, 0, 0);
            favOnlyBox.CheckedChanged += (s, e) => { favOnly = favOnlyBox.Checked; if (!loading) FilterList(); };
            filterBar.Controls.Add(favOnlyBox);
            runningBox.Text = "실행 시간 열";
            runningBox.AutoSize = true;
            runningBox.Margin = new Padding(12, 7, 0, 0);
            runningBox.CheckedChanged += (s, e) => SetRunningColumn(runningBox.Checked);
            filterBar.Controls.Add(runningBox);
            searchBox.Width = ScalePx(200);
            searchBox.BorderStyle = BorderStyle.FixedSingle;   // 굵은 입체 테두리가 다크에서 튀지 않게
            searchBox.Margin = new Padding(0, 4, 0, 0);
            searchBox.TextChanged += (s, e) => { search = searchBox.Text.Trim(); if (!loading) FilterList(); };
            searchBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { searchBox.Clear(); e.Handled = e.SuppressKeyPress = true; } };
            searchBox.HandleCreated += (s, e) => Native.SendMessage(searchBox.Handle, 0x1501 /*EM_SETCUEBANNER*/, (IntPtr)1, "앱 검색 (Ctrl+F)");
            filterBar.Controls.Add(searchBox);
            filterBar.Controls.SetChildIndex(searchBox, 0);   // 검색칸을 맨 앞에
            top.Controls.Add(tabBar, 0, 0);
            // 둘째 줄: 검색·필터 (첫 줄에 두면 좁은 창에서 기간 이동 버튼이 밀려난다), 오른쪽 끝에 타임라인 "되돌리기".
            // 따로 칸으로 묶어 두 열에 걸친다: 위쪽 표의 왼쪽 열에 넣으면 그 열이 넓어져 첫 줄의 오늘·설정 단추가 밀려난다
            var row2 = usageFilters = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row2.Controls.Add(filterBar, 0, 0);
            undoBtn.Text = "되돌리기";
            // 폭은 글자에 맞춘다: 켜진 상태는 기본 단추 그리기라 안쪽 여백이 커서, 고정 폭이면 "되돌리"로 잘렸다
            undoBtn.AutoSize = true;
            undoBtn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            undoBtn.Padding = new Padding(ScalePx(6), 0, ScalePx(6), 0);
            undoBtn.MinimumSize = new Size(0, ScalePx(28));
            undoBtn.Anchor = AnchorStyles.Right;
            undoBtn.Margin = new Padding(8, 6, 0, 0);
            undoBtn.FlatStyle = FlatStyle.Flat;
            undoBtn.FlatAppearance.BorderColor = theme.Border;
            undoBtn.Cursor = Cursors.Hand;
            undoBtn.Enabled = false;
            undoBtn.Visible = false;   // 일 보기에서만 (RefreshData)
            undoBtn.Click += (s, e) => { timeline.Undo(); timeline.Focus(); };
            undoTip.SetToolTip(undoBtn, "타임라인 확대를 한 단계 되돌립니다 (Z)");
            timeline.UndoChanged += () => undoBtn.Enabled = timeline.CanUndo;
            row2.Controls.Add(undoBtn, 1, 0);
            top.Controls.Add(row2, 0, 1);
            top.SetColumnSpan(row2, 2);

            var nav = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            settingsBtn.Text = "설정";
            settingsBtn.Width = ScalePx(56);
            settingsBtn.Margin = new Padding(8, 3, 0, 3);
            settingsBtn.Click += (s, e) => OpenSettings();
            foreach (var b in new[] { prevBtn, nextBtn, todayBtn, settingsBtn })
            {
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = theme.Border;
                b.Height = ScalePx(30);
                b.Cursor = Cursors.Hand;
            }
            prevBtn.Text = "◀"; prevBtn.Width = ScalePx(36);
            nextBtn.Text = "▶"; nextBtn.Width = ScalePx(36);
            todayBtn.Text = "오늘"; todayBtn.Width = ScalePx(56); todayBtn.Margin = new Padding(8, 3, 0, 3);
            periodLabel.AutoSize = false;   // 너비는 RefreshData에서 기간 종류별 고정값으로
            periodLabel.TextAlign = ContentAlignment.MiddleCenter;
            periodLabel.Font = boldFont;
            periodLabel.Margin = new Padding(4, 3, 4, 3);
            prevBtn.Click += (s, e) => MovePeriod(-1);
            nextBtn.Click += (s, e) => MovePeriod(1);
            todayBtn.Click += (s, e) => { anchor = DateTime.Today; RefreshData(); };
            nav.Controls.AddRange(new Control[] { prevBtn, periodLabel, nextBtn, todayBtn, settingsBtn });
            top.Controls.Add(nav, 1, 0);

            // 셋째 줄: 기록 프로그램이 꺼져 있을 때만 경고 띠
            warnBand.AutoSize = true;
            warnBand.WrapContents = false;
            warnBand.Dock = DockStyle.Fill;
            warnBand.Padding = new Padding(10, 4, 10, 4);
            warnBand.Margin = new Padding(0, 8, 0, 0);
            warnBand.Visible = false;
            warnBand.Controls.Add(new Label
            {
                Text = "⚠  기록 프로그램이 꺼져 있어 지금은 사용 시간이 기록되지 않습니다.",
                AutoSize = true, Tag = "warn", Margin = new Padding(0, ScalePx(7), 12, 0)
            });
            warnStart.Text = "기록 시작";
            warnStart.AutoSize = true;
            warnStart.MinimumSize = new Size(ScalePx(80), ScalePx(28));
            warnStart.Cursor = Cursors.Hand;
            warnStart.Click += (s, e) => StartRecorder();
            warnBand.Controls.Add(warnStart);
            top.Controls.Add(warnBand, 0, 2);
            top.SetColumnSpan(warnBand, 2);
            root.Controls.Add(top, 0, 0);
        }

        void BuildTimeline(TableLayoutPanel root)
        {
            timeline.Dock = DockStyle.Fill;
            timeline.Theme = theme;
            timeline.Margin = new Padding(0, 0, 0, 6);
            // 구간을 누르면 그 앱 선택, 이미 그 앱만 선택돼 있으면 선택 해제 (목록에서 같은 줄을 다시 누를 때와 같게)
            timeline.SegmentClicked += k =>
            {
                var sel = SelectedKeys();
                if (sel.Count == 1 && string.Equals(sel[0], k, StringComparison.OrdinalIgnoreCase)) list.SelectedItems.Clear();
                else SelectKey(k);
            };
            hourly.BarClicked += h => { if (period == Period.Day) timeline.ShowRange(anchor.Date.AddHours(h), anchor.Date.AddHours(h + 1)); };
            timeline.ColorOf = ColorOf;
            timeline.IconOf = k => k == HiddenKey ? null : icons.Get(k, PathOf(k));
            root.Controls.Add(timeline, 0, 1);
        }

        void BuildListAndDetail(TableLayoutPanel root)
        {
            split.Dock = DockStyle.Fill;
            split.FixedPanel = FixedPanel.Panel2;
            split.BackColor = theme.Border;
            split.Panel1.BackColor = theme.Back;
            split.Panel2.BackColor = theme.Panel;
            split.Panel2.Tag = "panel";
            split.SplitterWidth = 1;
            split.Margin = new Padding(0, 0, 0, 6);

            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = true;   // 합치기용
            list.BorderStyle = BorderStyle.None;
            list.OwnerDraw = true;     // 머리글을 테마 색으로 그린다
            list.DrawColumnHeader += DrawHeader;
            list.DrawRow = DrawRow;
            list.GotFocus += (s, e) => list.Invalidate();
            list.LostFocus += (s, e) => list.Invalidate();
            list.DoubleClick += (s, e) =>
            {
                var pt = list.PointToClient(Cursor.Position);
                var hit = list.HitTest(pt);
                if (hit.Item != null && IsOnStar(hit.Item, pt.X)) return;   // 별 자리를 빠르게 두 번 눌러도 이름 바꾸기 창을 띄우지 않는다
                var k = SelectedKeys();
                if (k.Count == 1 && k[0] == HiddenKey) showHiddenBox.Checked = true;   // 숨긴 앱 펼치기
                else Rename();
            };
            list.ContextMenuStrip = menu;
            list.KeepSelectionAt = IsOnStar;   // 선택한 줄의 별을 눌러도 선택은 그대로
            list.MouseClick += (s, e) =>
            {
                // 이름 칸의 별 자리를 누르면 즐겨찾기 켜고 끄기
                var hit = list.HitTest(e.Location);
                if (hit.Item == null || e.Button != MouseButtons.Left) return;
                if (IsOnStar(hit.Item, e.X)) ToggleFavorite(new List<string> { ((Row)hit.Item.Tag).Key });
            };
            list.SmallImageList = images;
            // Ctrl+휠: 목록 글자 크기 (넓은 화면·전체 화면에서 글자가 작다는 피드백). 이때는 목록을 굴리지 않는다
            list.MouseWheel += (s, e) =>
            {
                if ((ModifierKeys & Keys.Control) == 0) { wheelAccum = 0; return; }
                var he = e as HandledMouseEventArgs;
                if (he != null) he.Handled = true;
                wheelAccum += e.Delta;
                int steps = wheelAccum / 120;
                if (steps == 0) return;
                wheelAccum -= steps * 120;
                SetListZoom(listZoom + steps * UiPrefs.ZoomStep);
            };
            new ListFiller(list, () => theme.Back);   // 마지막 줄 아래로 열 구분선이 내려가지 않게
            list.BackColor = theme.Back;
            list.ForeColor = theme.Text;
            // 열 너비는 픽셀이라 배율에 맞춰 키운다 (정렬 화살표가 굵은 글씨로 붙어도 잘리지 않게)
            list.Columns.Add("이름", ScalePx(300));
            list.Columns.Add("활성 시간", ScalePx(110), HorizontalAlignment.Right);
            runningColWidth = ScalePx(110);
            list.Columns.Add("실행 시간", 0, HorizontalAlignment.Right);   // 기본 숨김: "실행 시간 열"을 켜면 넓힌다
            ratioColWidth = ScalePx(150);
            list.Columns.Add("비율", ratioColWidth, HorizontalAlignment.Right);   // 왼쪽에 비율 막대, 오른쪽에 숫자
            list.ColumnWidthChanged += (s, e) =>
            {
                if (fittingColumns) return;
                if (e.ColumnIndex == 2 && showRunning) runningColWidth = list.Columns[2].Width;
                if (e.ColumnIndex == 3) ratioColWidth = list.Columns[3].Width;
                if (e.ColumnIndex != 0) FitNameColumn();
            };
            list.ColumnClick += (s, e) => SortBy(e.Column);
            // 숨긴 실행 시간 열은 머리글 경계를 끌어도 넓어지지 않게
            list.ColumnWidthChanging += (s, e) => { if (e.ColumnIndex == 2 && !showRunning) { e.Cancel = true; e.NewWidth = 0; } };
            // 머리글에 마우스를 올리면 열의 뜻 (활성·실행 시간 차이와 "–"의 뜻)
            var headerTips = new HeaderTips(list, new[]
            {
                "선택한 줄을 한 번 더 누르면 선택이 풀리고, 빠르게 두 번 누르면 이름을 바꿀 수 있습니다.\n아이콘 오른쪽 별 자리를 누르면 즐겨찾기에 넣거나 뺍니다.\nCtrl+휠로 목록 글자 크기를 바꿉니다 (Ctrl+0: 기본 크기).",
                "활성 시간: 앱 창을 맨 앞에 두고 실제로 쓴 시간입니다.\n입력이 없으면(자리 비움) 세지 않지만, 소리가 나거나 전체 화면이면 셉니다.",
                "실행 시간: 앱 창이 열려 있거나 소리를 내던 시간입니다. 자리 비움 중에도 셉니다.\n'–'는 실행 시간을 세지 않는 항목입니다 (Windows 탐색기·바탕화면은 늘 켜져 있어 활성 시간만 셉니다).",
                "비율: 이 기간 전체 활성 시간 중 이 앱의 몫입니다. 막대는 가장 많이 쓴 앱을 꽉 찬 길이로 그립니다."
            });
            FormClosed += (s, e) => { headerTips.Dispose(); undoTip.Dispose(); };
            list.SelectedIndexChanged += (s, e) => { if (!suppressSelect) OnSelectionLater(); };
            list.Resize += (s, e) => { FitNameColumn(); FitNameColumnLater(); };
            list.ClientSizeChanged += (s, e) => FitNameColumnLater();   // 세로 스크롤바가 생기거나 없어질 때 (창 크기는 그대로)
            split.Panel1.Controls.Add(list);

            detail.Theme = theme;
            detail.BackColor = theme.Panel;
            detail.TitleFont = titleFont; detail.HeaderFont = boldFont;
            split.Panel2.Controls.Add(detail);
            root.Controls.Add(split, 0, 2);
        }

        void BuildCharts(TableLayoutPanel root)
        {
            charts.Dock = DockStyle.Fill;
            charts.ColumnCount = 2;
            charts.RowCount = 1;
            charts.Margin = new Padding(0, 0, 0, 4);
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var c in new[] { trend, hourly })
            {
                c.Dock = DockStyle.Fill;
                c.Theme = theme;
                c.Margin = Padding.Empty;
            }
            charts.Controls.Add(trend, 0, 0);
            charts.Controls.Add(hourly, 1, 0);
            root.Controls.Add(charts, 0, 3);
        }

        void BuildBottomBar(TableLayoutPanel root)
        {
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            // 오늘 생긴 오류(기록 모드·화면 모드 모두)가 있으면 표시, 누르면 로그를 연다
            errorLink.AutoSize = true;
            errorLink.Visible = false;
            errorLink.Tag = "danger";
            errorLink.Margin = new Padding(8, 4, 0, 0);
            errorLink.LinkClicked += (s, e) =>
            {
                try { Process.Start("notepad.exe", "\"" + Path.Combine(dataDir, "error.log") + "\""); } catch { }
            };
            summary.AutoSize = true;
            summary.Margin = new Padding(0, 4, 0, 0);
            status.AutoSize = true;
            status.Tag = "subtle";
            status.Margin = new Padding(0, 4, 0, 0);
            bottom.Controls.Add(summary, 0, 0);
            bottom.Controls.Add(status, 1, 0);
            bottom.Controls.Add(errorLink, 2, 0);
            root.Controls.Add(bottom, 0, 5);
        }

        void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            string text = e.Header.Text + (e.ColumnIndex == sortCol ? (sortAsc ? " ▲" : " ▼") : "");
            // 머리글도 목록 글자 크기(Ctrl+휠)를 따른다 (머리글 높이는 목록 글꼴에 맞춰 Windows가 바꾼다)
            Font f = e.ColumnIndex == sortCol ? (listBoldFont ?? boldFont) : (listFont ?? Font);
            ListPaint.Header(e, theme, text, f);
        }

        int StarWidth { get { return images.ImageSize.Width; } }

        bool IsOnStar(ListViewItem item, int x)
        {
            var row = (Row)item.Tag;
            if (row.Key == HiddenKey) return false;
            var b = item.GetBounds(ItemBoundsPortion.Entire);
            int pad = ScalePx(4);
            int x0 = b.X + pad + images.ImageSize.Width + pad;
            return x >= x0 && x <= x0 + StarWidth;
        }

        /// <summary>검색: 표시 이름이나 원래 이름에 검색어가 들어 있으면.</summary>
        bool Matches(Row r)
        {
            var ci = CultureInfo.CurrentCulture.CompareInfo;
            if (ci.IndexOf(r.Name, search, CompareOptions.IgnoreCase) >= 0) return true;
            if (r.Key != HiddenKey && ci.IndexOf(catalog.OriginalName(r.Key), search, CompareOptions.IgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>목록 줄 그리기: 테마 색 배경·선택 색, 첫 칸은 아이콘 + 이름.</summary>
        void DrawRow(Graphics g, int index)
        {
            const TextFormatFlags text = ListPaint.Text;
            var item = list.Items[index];
            var row = (Row)item.Tag;
            var bounds = item.Bounds;
            var cells = ListPaint.Row(g, theme, list, item);

            int sz = images.ImageSize.Width, pad = ScalePx(4);
            var img = ListIcons.Get(row.Key, PathOf(row.Key));
            if (img != null) g.DrawImage(img, bounds.X + pad, bounds.Y + (bounds.Height - sz) / 2, sz, sz);
            DrawRatioBar(g, cells[3], row);

            Color fore = row.Hidden ? theme.Subtle : theme.Text;
            // 아이콘 옆 별 자리: 즐겨찾기면 노란 별 (자리는 항상 비워 둬서 이름 줄이 맞는다)
            var star = new Rectangle(bounds.X + pad + sz + pad, bounds.Y, StarWidth, bounds.Height);
            if (row.Favorite)
                TextRenderer.DrawText(g, "★", list.Font, star, theme.Dark ? Color.FromArgb(0xc9, 0x85, 0x00) : Color.FromArgb(0xed, 0xa1, 0x00),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, item.Text, list.Font, new Rectangle(star.Right + 2, bounds.Y, cells[0].Right - star.Right - 4, bounds.Height), fore, text);
            for (int i = 1; i < cells.Length; i++)
                if (cells[i].Width > 0)   // 숨긴 실행 시간 열
                    TextRenderer.DrawText(g, item.SubItems[i].Text, list.Font, new Rectangle(cells[i].X + 4, bounds.Y, cells[i].Width - 10, bounds.Height), fore, text | TextFormatFlags.Right);
        }

        double maxRatio;
        int ratioTextWidth;

        /// <summary>비율 칸 왼쪽에 앱 색 막대를 그린다 (가장 많이 쓴 앱이 꽉 찬 길이). 오른쪽은 숫자 자리.</summary>
        void DrawRatioBar(Graphics g, Rectangle cell, Row row)
        {
            if (row.Ratio <= 0 || maxRatio <= 0) return;
            if (ratioTextWidth == 0) ratioTextWidth = TextRenderer.MeasureText("100.0%", list.Font).Width;
            int left = cell.X + ScalePx(8), right = cell.Right - ratioTextWidth - ScalePx(12);
            int full = right - left;
            if (full < ScalePx(16)) return;   // 칸이 좁으면 숫자만
            int h = Math.Max(ScalePx(4), cell.Height / 4);
            int y = cell.Y + (cell.Height - h) / 2;
            using (var track = new SolidBrush(theme.Track)) g.FillRectangle(track, left, y, full, h);
            int w = Math.Max(1, (int)Math.Round(full * row.Ratio / maxRatio));
            Color c = row.Hidden ? theme.Subtle : ColorOf(row.Key);   // 타임라인·그래프와 같은 앱 색
            using (var bar = new SolidBrush(c)) g.FillRectangle(bar, left, y, w, h);
        }
    }
}

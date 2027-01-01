using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 통계 창의 프로세스 탭. 위에서부터: 필터 / PC 전체 그래프 / 프로그램 목록 + 상세 / 고른 프로그램의 CPU·메모리 그래프.
    /// 창이 없는 프로그램까지 무엇이 언제 CPU를 썼는지 보여 주기만 하고, 수상한지 판단하거나 경고하지 않는다.
    /// 기간과 이동 단추는 사용 시간 탭과 함께 쓴다 (MainForm). 처음 이 탭을 열 때 만든다.
    /// </summary>
    sealed partial class ProcessView : Panel
    {
        /// <summary>지금 이 순간의 상태 (보고 있는 기간과 상관없다).</summary>
        enum Now { Off, Background, Window }

        sealed class Row
        {
            public ProcStat Stat;
            public string Name, Folder;      // Folder: 이름이 같은 프로그램이 여럿일 때만
            public Now Now;
            public double Away, Cpu;         // 필터를 반영한 CPU 시간 (PC 전체 기준, 초)
        }

        readonly string dataDir;
        readonly SignatureStore signatures;
        Theme theme;
        Font titleFont, boldFont, listFont, listBoldFont;

        // 보고 있는 것
        ProcReport report;
        Period period;
        DateTime from, now;
        bool recorderAlive;
        int idleMinutes = 5;
        Dictionary<string, bool> live = new Dictionary<string, bool>();      // 지금 돌고 있는 프로그램 → 창이 있는지
        readonly List<Row> rows = new List<Row>();
        int sortCol = ColAway;
        bool sortAsc, filling;
        string search = "";

        const int ColNow = 0, ColName = 1, ColAway = 2, ColCpu = 3, ColRam = 4, ColSeen = 5;

        // 컨트롤
        readonly TableLayoutPanel content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
        readonly FlowLayoutPanel intro = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Visible = false };
        readonly FlowLayoutPanel notice = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Tag = "warn", Visible = false };
        readonly TextBox searchBox = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        readonly CheckBox backBox = new Themer.ThemedCheckBox { Text = "백그라운드만", AutoSize = true };
        readonly CheckBox awayBox = new Themer.ThemedCheckBox { Text = "자리 비움 중만", AutoSize = true };
        readonly CheckBox newBox = new Themer.ThemedCheckBox { Text = "처음 보는 것만", AutoSize = true };
        readonly AppListView list = new AppListView();
        readonly ThinSplit split = new ThinSplit();
        readonly DetailPanel detail = new DetailPanel();
        readonly ProcChart pcChart = new ProcChart { Dock = DockStyle.Fill }, cpuChart = new ProcChart { Dock = DockStyle.Fill }, ramChart = new ProcChart { Dock = DockStyle.Fill };
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000 };
        HeaderTips headerTips;

        /// <summary>"기록 켜기"를 눌렀을 때.</summary>
        public event Action TurnOn;

        /// <summary>목록에서 Ctrl+휠을 굴렸을 때 (칸 수).</summary>
        public event Action<int> Zoom;

        /// <summary>창 맨 아래 줄에 보일 요약.</summary>
        public string Summary { get; private set; }

        public ProcessView(string dataDir, Theme theme, Font titleFont, Font boldFont)
        {
            this.dataDir = dataDir;
            this.theme = theme;
            this.titleFont = titleFont;
            this.boldFont = boldFont;
            scale = UiScale.OfFont(boldFont);
            signatures = new SignatureStore(dataDir);
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            Summary = "";
        }

        /// <summary>창에 붙인 뒤에 부른다: 배율과 글꼴을 창에서 물려받아야 크기를 정할 수 있다.</summary>
        public void Build()
        {
            SuspendLayout();
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, S(MinChart)));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, S(MinChart)));
            BuildFilters();
            BuildNotice();
            pcChart.Margin = new Padding(0, 0, 0, 6);
            content.Controls.Add(pcChart, 0, 2);
            BuildList();
            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            charts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cpuChart.Margin = new Padding(0, 0, 8, 0);
            ramChart.Margin = new Padding(8, 0, 0, 0);
            charts.Controls.Add(cpuChart, 0, 0);
            charts.Controls.Add(ramChart, 1, 0);
            content.Controls.Add(charts, 0, 4);
            BuildIntro();
            Controls.Add(content);
            Controls.Add(intro);
            ResumeLayout(true);
            FitDetail();
            split.SplitterMoving += (s, e) => splitMoved = true;      // 직접 끌 때만 온다
        }

        double scale;      // 글꼴에 맞춘 배율. 미리 계산해 둔다: 창을 닫을 때 글꼴이 먼저 없어진 뒤에도 크기 바뀜이 온다
        int S(int px) { return (int)Math.Round(px * scale); }

        const int MinChart = 88, MaxChart = 150, MinList = 140;

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitCharts();
            FitDetail();
        }

        /// <summary>그래프 높이를 창 높이에 맞춘다. 낮은 창에서는 목록 자리를 남기려고 아래 그래프부터 감춘다.</summary>
        void FitCharts()
        {
            if (content.RowStyles.Count < 5 || Height == 0) return;
            int h = Math.Max(S(MinChart), Math.Min(S(MaxChart), Height * 21 / 100));
            int room = Height - S(44) - (notice.Visible ? S(48) : 0) - S(MinList);      // 필터 줄과 안내 띠, 목록
            int pcHeight = room >= h ? h : 0, programHeight = room >= 2 * h ? h : 0;
            if ((int)content.RowStyles[2].Height != pcHeight) content.RowStyles[2].Height = pcHeight;
            if ((int)content.RowStyles[4].Height != programHeight) content.RowStyles[4].Height = programHeight;
        }

        bool splitMoved;

        void FitDetail()
        {
            int detailWidth = Math.Max(S(230), Math.Min(S(340), split.Width * 31 / 100));
            if (!splitMoved && split.Width >= detailWidth + S(120)) split.SplitterDistance = split.Width - detailWidth;
        }

        public Theme Theme { get { return theme; } set { theme = value; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tips.Dispose(); if (headerTips != null) headerTips.Dispose(); }
            base.Dispose(disposing);
        }

        public void FocusSearch() { searchBox.Focus(); searchBox.SelectAll(); }

        /// <summary>목록 글자 크기는 사용 시간 탭과 함께 바뀐다. 줄 높이는 아이콘 목록의 크기를 따른다.</summary>
        public void SetListFont(Font font, Font bold, ImageList rowHeight)
        {
            listFont = font; listBoldFont = bold;
            list.Font = font;
            if (list.SmallImageList != rowHeight) list.SmallImageList = rowHeight;
            FitNameColumn();
            list.Invalidate();
        }

        /// <summary>배율이 다른 모니터로 옮겼을 때: 직접 정한 픽셀 값을 맞춘다.</summary>
        public void Rescale(double ratio, Font title, Font header)
        {
            titleFont = title; boldFont = header;
            scale = UiScale.OfFont(header);
            detail.TitleFont = title; detail.HeaderFont = header;
            foreach (var l in introTitles) l.Font = title;
            foreach (var l in introHeaders) l.Font = header;
            for (int i = 0; i < columnWidth.Length; i++) columnWidth[i] *= ratio;
            FitCharts();
            if (splitMoved) split.SetRight((int)Math.Round(split.Panel2.Width * ratio));
            FitDetail();
            FitNameColumn();
        }

        // ---------- 배치 ----------

        void BuildFilters()
        {
            var bar = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
            searchBox.Width = S(200);
            searchBox.Margin = new Padding(0, 4, 0, 0);
            searchBox.TextChanged += (s, e) => { search = searchBox.Text.Trim(); Populate(); ShowSelected(); };
            searchBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { searchBox.Clear(); e.Handled = e.SuppressKeyPress = true; } };
            searchBox.HandleCreated += (s, e) => Native.SendMessage(searchBox.Handle, 0x1501 /*EM_SETCUEBANNER*/, (IntPtr)1, "이름·경로 검색 (Ctrl+F)");
            bar.Controls.Add(searchBox);
            foreach (var box in new[] { backBox, awayBox, newBox })
            {
                box.Margin = new Padding(14, 7, 0, 0);
                box.CheckedChanged += (s, e) => { Populate(); ShowSelected(); };
                bar.Controls.Add(box);
            }
            tips.SetToolTip(backBox, "창이 없던 시간만 셉니다. 창을 잠깐 띄웠던 프로그램도 창이 없던 동안 쓴 만큼 보입니다.");
            tips.SetToolTip(awayBox, "자리 비움·잠금 중이거나, 소리나 영상 때문에 사용 중이었어도 입력이 오래 없던 시간만 셉니다.");
            tips.SetToolTip(newBox, "보고 있는 기간에 처음 나타난 프로그램만 보입니다. 경로를 읽을 수 없는 프로그램은 늘 보입니다.");
            content.Controls.Add(bar, 0, 0);
        }

        Button TurnOnButton()
        {
            var b = new Button { Text = "기록 켜기", AutoSize = true, MinimumSize = new Size(S(96), S(30)), Cursor = Cursors.Hand };
            b.Click += (s, e) => { if (TurnOn != null) TurnOn(); };
            return b;
        }

        void BuildNotice()
        {
            notice.Padding = new Padding(10, 4, 10, 4);
            notice.Margin = new Padding(0, 0, 0, 8);
            notice.Controls.Add(new Label { Text = "지금은 프로세스를 기록하지 않습니다. 전에 기록한 것만 보입니다.", AutoSize = true, Tag = "warn", Margin = new Padding(0, S(8), 12, 0) });
            notice.Controls.Add(TurnOnButton());
            content.Controls.Add(notice, 0, 1);
        }

        readonly List<Label> introTitles = new List<Label>(), introHeaders = new List<Label>();

        void BuildIntro()
        {
            intro.Padding = new Padding(S(24), S(28), S(24), S(16));
            Action<string, Font, string, int> text = (s, f, tag, gap) =>
            {
                var l = new Label { Text = s, Tag = tag, AutoSize = true, MaximumSize = new Size(S(640), 0), Margin = new Padding(0, 0, 0, gap) };
                if (f != null) { l.Font = f; (f == titleFont ? introTitles : introHeaders).Add(l); }
                intro.Controls.Add(l);
            };
            text("프로세스 기록이 꺼져 있습니다", titleFont, null, S(10));
            text("켜 두면 창이 없는 프로그램까지, 무엇이 언제 CPU와 메모리를 썼는지 남습니다.\n자리를 비운 동안 낯선 프로그램이 돌고 있지 않았는지 볼 때 씁니다.", null, null, S(16));
            text("기록하는 것", boldFont, null, S(4));
            text("프로그램 이름과 경로, CPU와 메모리 사용량, 켜지고 꺼진 시각과 그 프로그램을 띄운 프로그램, PC 전체의 CPU·GPU 사용률", null, "subtle", S(12));
            text("저장하지 않는 것", boldFont, null, S(4));
            text("명령줄(비밀번호가 들어 있을 수 있음), 통신 상대 주소, 창 제목", null, "subtle", S(12));
            text("알아 둘 점", boldFont, null, S(4));
            text("기록만 하고 수상한지 판단하지 않습니다. 백신을 대신하지 않습니다.\n기록은 이 PC에만 저장되고, 석 달에 30–100MB쯤 씁니다. 보관 기간과 끄기는 설정에 있습니다.", null, "subtle", S(20));
            intro.Controls.Add(TurnOnButton());
        }

        void BuildList()
        {
            split.Margin = new Padding(0, 0, 0, 6);
            split.Panel1.BackColor = theme.Back;
            split.Panel2.Tag = "panel";
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.BorderStyle = BorderStyle.None;
            list.OwnerDraw = true;
            list.DrawColumnHeader += (s, e) => ListPaint.Header(e, theme, e.Header.Text + (e.ColumnIndex == sortCol ? (sortAsc ? " ▲" : " ▼") : ""), e.ColumnIndex == sortCol ? listBoldFont ?? boldFont : list.Font);
            list.DrawRow = DrawRow;
            list.GotFocus += (s, e) => list.Invalidate();
            list.LostFocus += (s, e) => list.Invalidate();
            columnWidth = new double[] { S(94), 0, S(134), S(88), S(92), S(88) };
            string[] headers = { "지금", "이름", "자리 비움 중 CPU", "전체 CPU", "메모리 최고", "처음 본 때" };
            for (int i = 0; i < headers.Length; i++) list.Columns.Add(headers[i], (int)columnWidth[i], i >= ColAway ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            list.ColumnClick += (s, e) =>
            {
                if (e.Column == sortCol) sortAsc = !sortAsc; else { sortCol = e.Column; sortAsc = e.Column == ColName; }
                Populate();
            };
            list.ColumnWidthChanged += (s, e) =>
            {
                if (fitting || e.ColumnIndex == ColName) return;
                if (list.Columns[e.ColumnIndex].Width > S(20)) columnWidth[e.ColumnIndex] = list.Columns[e.ColumnIndex].Width / FontZoom;
                FitNameColumn();
            };
            list.Resize += (s, e) => FitNameColumn();
            list.SelectedIndexChanged += (s, e) => { if (!filling) ShowSelectedLater(); };
            ListPaint.ZoomOnWheel(list, steps => { if (Zoom != null) Zoom(steps); });
            new ListFiller(list, () => theme.Back);
            headerTips = new HeaderTips(list, new[]
            {
                "보고 있는 기간과 상관없이 지금 이 순간의 상태입니다.\n● 창 있음: 창이 열려 있습니다 (다른 창에 가려졌거나 최소화한 것도).\n○ 백그라운드: 창 없이 돌고 있습니다.\n창이 있다고 안전하다는 뜻은 아닙니다.",
                "실행 파일 이름입니다. 이름은 꾸밀 수 있으니 오른쪽에 나오는 경로와 서명자를 함께 보십시오.",
                "자리를 비웠거나 잠갔거나 입력이 오래 없던 동안 쓴 CPU 시간입니다.\nPC 전체를 다 쓴 시간으로 셉니다: 1시간 동안 PC의 60%를 썼으면 36분입니다.",
                "이 기간에 쓴 CPU 시간입니다. PC 전체를 다 쓴 시간으로 셉니다.",
                "1분마다 잰 메모리의 최고값입니다. 작업 관리자의 메모리와 같은 방식입니다.",
                "이 프로그램을 처음 기록한 때입니다.\n'켜기 전부터'는 기록을 켰을 때 이미 돌고 있던 프로그램입니다."
            });
            split.Panel1.Controls.Add(list);
            detail.Theme = theme;
            detail.TitleFont = titleFont; detail.HeaderFont = boldFont;
            split.Panel2.Controls.Add(detail);
            content.Controls.Add(split, 0, 3);
        }

        bool fitting;
        double[] columnWidth;      // 이름을 뺀 열의 원래 너비 (목록 글자 크기 100%일 때)
        double FontZoom { get { return listFont == null ? 1 : listFont.Size / Font.Size; } }

        /// <summary>
        /// 이름 열을 남는 폭에 맞춘다 (가로 스크롤바는 쓰지 않는다). 이름이 너무 좁아지면 오른쪽 열부터 숨긴다: 숨긴 값은 상세 정보에 나온다.
        /// 세로 스크롤바 자리는 늘 비워 둔다: 있고 없고에 따라 폭을 바꾸면, 목록이 아주 낮을 때 스크롤바가 생겼다 없어졌다 하며 끝없이 되풀이된다.
        /// </summary>
        void FitNameColumn()
        {
            if (fitting || columnWidth == null || list.Columns.Count < columnWidth.Length || list.Width <= 0) return;
            double z = FontZoom;
            int room = list.Width - SystemInformation.VerticalScrollBarWidth - 4, shown = columnWidth.Length;
            Func<int, int> width = i => (int)Math.Round(columnWidth[i] * z);
            Func<int> name = () => { int w = room; for (int i = 0; i < shown; i++) w -= width(i); return w; };
            while (shown > ColCpu && name() < S(130) * z) shown--;
            var want = new int[columnWidth.Length];
            bool same = true;
            for (int i = 0; i < want.Length; i++)
            {
                want[i] = i == ColName ? Math.Max(S(90), name()) : i < shown ? width(i) : 0;
                same &= list.Columns[i].Width == want[i];
            }
            if (same) return;
            fitting = true;
            list.BeginUpdate();      // 열 하나를 바꿀 때마다 목록 전체를 다시 그린다
            try { for (int i = 0; i < want.Length; i++) if (list.Columns[i].Width != want[i]) list.Columns[i].Width = want[i]; }
            finally { list.EndUpdate(); fitting = false; }
        }

        void DrawRow(Graphics g, int index)
        {
            var item = list.Items[index];
            var r = (Row)item.Tag;
            var cells = ListPaint.Row(g, theme, list, item);
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].Width == 0) continue;
                var c = new Rectangle(cells[i].X + (i == 0 ? S(8) : 4), cells[i].Y, cells[i].Width - (i == 0 ? S(8) : 10), cells[i].Height);
                bool dim = i == ColNow && r.Now != Now.Window || i == ColSeen;
                TextRenderer.DrawText(g, item.SubItems[i].Text, list.Font, c, dim ? theme.Subtle : theme.Text, ListPaint.Text | (i >= ColAway ? TextFormatFlags.Right : 0));
                if (i != ColName || r.Folder == null) continue;
                int w = TextRenderer.MeasureText(g, r.Name, list.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;      // 이름이 같은 다른 프로그램과 구분하도록 폴더도
                if (c.Width - w > S(40)) TextRenderer.DrawText(g, r.Folder, list.Font, new Rectangle(c.X + w, c.Y, c.Width - w, c.Height), theme.Subtle, ListPaint.Text | TextFormatFlags.PathEllipsis);
            }
        }

        // ---------- 자료 ----------

        /// <summary>기간의 기록을 다시 읽어 모두 고친다.</summary>
        public void RefreshData(Period period, DateTime from, DateTime to, DateTime now, bool recorderAlive)
        {
            this.period = period; this.from = from; this.now = now; this.recorderAlive = recorderAlive;
            var settings = new Settings(dataDir);
            idleMinutes = settings.IdleMinutes;
            bool on = settings.ProcMonitor, any = File.Exists(Path.Combine(dataDir, ProcFormat.ListFile));
            intro.Visible = !on && !any;
            content.Visible = !intro.Visible;
            Summary = "";
            if (intro.Visible) return;
            notice.Visible = !on;
            FitCharts();
            report = ProcReport.Load(dataDir, period, from, to, now, recorderAlive, idleMinutes);
            live = ProcLive.Read();
            Populate();
            ShowSelected();
            ShowPc();
        }

        void Populate()
        {
            if (report == null) return;
            var keep = Selected();
            rows.Clear();
            var ci = CultureInfo.CurrentCulture.CompareInfo;
            foreach (var s in report.Programs.Values)
            {
                var r = new Row { Stat = s, Name = NameOf(s), Cpu = backBox.Checked ? s.Total.Back : s.Total.Cpu, Away = backBox.Checked ? s.Total.AwayBack : s.Total.Away };
                if (backBox.Checked && r.Cpu <= 0 || awayBox.Checked && r.Away <= 0) continue;
                if (newBox.Checked && !IsNew(s)) continue;
                if (search.Length > 0 && ci.IndexOf(r.Name, search, CompareOptions.IgnoreCase) < 0 && ci.IndexOf(s.Program.Path, search, CompareOptions.IgnoreCase) < 0) continue;
                bool window;
                if (live.TryGetValue(s.Program.Key, out window)) r.Now = window ? Now.Window : Now.Background;
                rows.Add(r);
            }
            foreach (var same in report.Programs.Values.GroupBy(s => s.Program.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                foreach (var s in same)
                {
                    var r = rows.Find(x => x.Stat == s);
                    if (r != null && s.Program.Path.LastIndexOf('\\') > 0) r.Folder = s.Program.Path.Substring(0, s.Program.Path.LastIndexOf('\\'));
                }

            Comparison<Row> cmp;
            switch (sortCol)
            {
                case ColNow: cmp = (a, b) => a.Now.CompareTo(b.Now); break;
                case ColName: cmp = (a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                case ColCpu: cmp = (a, b) => a.Cpu.CompareTo(b.Cpu); break;
                case ColRam: cmp = (a, b) => a.Stat.Total.RamMax.CompareTo(b.Stat.Total.RamMax); break;
                case ColSeen: cmp = (a, b) => Seen(a.Stat).CompareTo(Seen(b.Stat)); break;
                default: cmp = (a, b) => a.Away.CompareTo(b.Away); break;
            }
            rows.Sort((a, b) =>
            {
                int c = sortAsc ? cmp(a, b) : cmp(b, a);
                if (c == 0) c = b.Cpu.CompareTo(a.Cpu);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });

            filling = true;
            list.BeginUpdate();
            try
            {
                bool same = list.Items.Count == rows.Count;
                for (int i = 0; same && i < rows.Count; i++) same = ((Row)list.Items[i].Tag).Stat.Program.Id == rows[i].Stat.Program.Id;
                if (!same) list.Items.Clear();
                var added = new List<ListViewItem>();
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    string[] cells =
                    {
                        r.Now == Now.Window ? "● 창 있음" : r.Now == Now.Background ? "○ 백그라운드" : "꺼짐", r.Name, CpuTime(r.Away), awayBox.Checked ? "" : CpuTime(r.Cpu),
                        r.Stat.Total.RamMax > 0 ? Ram(r.Stat.Total.RamMax) : "–", SeenText(r.Stat)
                    };
                    if (same)
                    {
                        var item = list.Items[i];
                        item.Tag = r;
                        for (int c = 0; c < cells.Length; c++) if (item.SubItems[c].Text != cells[c]) item.SubItems[c].Text = cells[c];
                    }
                    else added.Add(new ListViewItem(cells) { Tag = r });
                }
                if (!same) list.Items.AddRange(added.ToArray());
                foreach (ListViewItem item in list.Items)
                {
                    bool sel = keep != null && ((Row)item.Tag).Stat.Program.Id == keep.Program.Id;
                    if (item.Selected != sel) item.Selected = sel;
                }
            }
            finally { list.EndUpdate(); filling = false; }
            SortArrow.RepaintHeader(list);
            FitNameColumn();
            list.Invalidate();
            Summarize();
        }

        static string NameOf(ProcStat s) { return s.NoPath ? s.Program.Name + " (경로 없음)" : s.Program.Name; }

        /// <summary>보고 있는 기간에 처음 나타난 것. 경로를 읽을 수 없는 것은 진짜인지 알 수 없어 늘 보인다.</summary>
        bool IsNew(ProcStat s)
        {
            return s.NoPath || !s.Program.First && s.Program.FirstSeen >= report.From && s.Program.FirstSeen < report.To;
        }

        static DateTime Seen(ProcStat s) { return s.Program.First ? DateTime.MinValue : s.Program.FirstSeen; }

        string SeenText(ProcStat s)
        {
            if (s.Program.First) return "켜기 전부터";
            var t = s.Program.FirstSeen;
            return t.Date == now.Date ? "오늘 " + t.ToString("HH:mm") : t.Year == now.Year ? t.ToString("MM-dd HH:mm") : t.ToString("yyyy-MM-dd");
        }

        ProcStat Selected() { return list.SelectedItems.Count == 0 ? null : ((Row)list.SelectedItems[0].Tag).Stat; }

        bool selectionPending;
        void ShowSelectedLater()      // 다른 줄을 고르면 두 번 알려 온다 (MainForm.OnSelectionLater)
        {
            if (selectionPending) return;
            selectionPending = true;
            BeginInvoke((Action)(() => { selectionPending = false; if (!IsDisposed) ShowSelected(); }));
        }

        void ShowSelected()
        {
            if (report == null) return;
            var s = Selected();
            ShowDetail(s);
            ShowProgram(s);
        }

        void Summarize()
        {
            int on = 0, away = 0;
            foreach (var p in report.Pc) { on += p.Minutes; away += p.AwayMinutes; }
            string counted = backBox.Checked && awayBox.Checked ? "자리 비움 중에 창이 없던 시간만 셈" : backBox.Checked ? "창이 없던 시간만 셈" : awayBox.Checked ? "자리 비움 중만 셈" : null;
            Summary = "프로그램 " + rows.Count + "개" + (rows.Count < report.Programs.Count ? " (모두 " + report.Programs.Count + "개)" : "")
                + "   ·   기록한 시간 " + Fmt.Short(on * 60.0) + "   ·   그중 자리 비움 " + Fmt.Short(away * 60.0) + (counted == null ? "" : "   ·   " + counted);
            if (SummaryChanged != null) SummaryChanged();
        }

        /// <summary>필터를 바꿔 요약이 바뀌었을 때.</summary>
        public event Action SummaryChanged;

        // ---------- 숫자 표기 ----------

        /// <summary>CPU 시간. 대부분의 프로그램이 하루에 몇 초만 쓰므로 초 단위까지 보인다.</summary>
        internal static string CpuTime(double sec)
        {
            if (sec <= 0) return "–";
            if (sec < 0.05) return "0.1초 미만";
            if (sec < 9.95) return sec.ToString("0.0", CultureInfo.InvariantCulture) + "초";
            return sec < 3600 ? Fmt.Long(sec) : Fmt.Short(sec);
        }

        internal static string Percent(double v) { return double.IsNaN(v) ? "–" : v > 0 && v < 0.05 ? "0.1% 미만" : v.ToString("0.0", CultureInfo.InvariantCulture) + "%"; }

        internal static string Ram(double mb)
        {
            return mb < 1 ? "1 MB 미만" : mb < 1000 ? Math.Round(mb).ToString(CultureInfo.InvariantCulture) + " MB" : (mb / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }
    }

    /// <summary>지금 돌고 있는 프로그램들.</summary>
    static class ProcLive
    {
        /// <summary>프로그램(ProcProgram.Key) → 창이 있는지. 300개쯤에 약 10ms.</summary>
        public static Dictionary<string, bool> Read()
        {
            var d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var env = new RealEnv(new AppResolver(new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase)));
                var source = new RealProcSource(env.AppWindowPids);
                var windows = source.WindowPids();
                foreach (var s in source.All())
                {
                    if (s.Pid == 0) continue;
                    var g = ProcProgram.Identify(s, source.PathOf);
                    bool window;
                    d.TryGetValue(g.Key, out window);
                    d[g.Key] = window || windows.Contains(s.Pid) && !AppResolver.IsShell(g.Name);
                }
            }
            catch (Exception ex) { ErrorLog.Write("proc-live", ex); }
            return d;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 화면 모드 메인 창. 맨 위에서 사용 시간과 프로세스(ProcessView)를 바꾼다. 기간 탭·이동과 맨 아래 상태 줄은 두 탭이 함께 쓴다.
    /// 사용 시간 탭은 위에서부터: 기간 탭·이동 / 타임라인(일 탭만) / 목록 + 상세 / 시간대별 그래프 / 요약.
    /// </summary>
    sealed partial class MainForm : ThemedForm
    {
        public const string WindowTitle = "사용 시간 기록";

        sealed class Row
        {
            public string Key, Name;
            public double Active, Running, Ratio;
            public bool Hidden;
            public bool Favorite;
        }

        readonly string dataDir;
        Theme theme = Theme.FromSystem();
        bool showHidden;
        public bool DevMode;                       // --data로 실행 (자동 시작을 건드리지 않음)
        readonly CheckBox showHiddenBox = new Themer.ThemedCheckBox();
        readonly CheckBox favOnlyBox = new Themer.ThemedCheckBox();
        readonly TextBox searchBox = new TextBox();
        string search = "";
        bool favOnly;
        // 실행 시간 열: 기본은 숨김 (활성 시간과 나란히 보면 활성이 늘 짧아 적게 느껴진다는 피드백). 상세 패널에는 늘 표시
        readonly CheckBox runningBox = new Themer.ThemedCheckBox();
        bool showRunning;
        int runningColWidth;
        int ratioColWidth;        // 비율 열의 원래 너비 (좁은 창에서는 FitNameColumn이 잠시 줄인다)
        bool fittingColumns;      // FitNameColumn이 열 너비를 바꾸는 중 (사용자가 끈 너비와 구분)
        readonly Button settingsBtn = new Button();
        readonly Button undoBtn = new Themer.FlatButton();   // 타임라인 확대 되돌리기 (일 보기, Z와 같음)
        readonly ToolTip undoTip = new ToolTip();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        ToolStripMenuItem miRename, miHide, miFavorite, miMerge, miUnmerge, miExclude, miDelete;
        AppCatalog catalog;
        HashSet<string> excludedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IconCache icons;
        readonly IconStore iconStore;
        readonly ImageList images = new ImageList { ColorDepth = ColorDepth.Depth32Bit };
        Period period = Period.Day;
        DateTime anchor = DateTime.Today;
        UsageSummary sum;
        List<Row> rows = new List<Row>();
        int sortCol = 1;
        bool sortAsc;
        bool recorderAlive;
        bool uninstalled;
        bool inDialog;
        bool loading;
        bool suppressSelect;

        // 컨트롤
        TableLayoutPanel rootLayout;
        readonly RadioButton usageTab = new Themer.ViewTab(), procTab = new Themer.ViewTab();
        ProcessView proc;         // 프로세스 탭 (처음 열 때 만든다)
        bool procMode, yearBeforeProc;
        readonly RadioButton[] tabs = new RadioButton[4];
        readonly Button prevBtn = new Themer.FlatButton(), nextBtn = new Themer.FlatButton(), todayBtn = new Themer.FlatButton();
        readonly Label periodLabel = new Label();
        readonly TimelineControl timeline = new TimelineControl();
        readonly AppListView list = new AppListView();
        readonly ThinSplit split = new ThinSplit();
        readonly DetailPanel detail = new DetailPanel();
        readonly HourlyChart hourly = new HourlyChart();
        readonly HourlyChart trend = new HourlyChart();      // 주·월·년의 날짜별(월별) 추이
        readonly TableLayoutPanel charts = new TableLayoutPanel();
        readonly Label summary = new Label();
        readonly Label status = new Label();
        // 기록 프로그램이 꺼져 있을 때 위쪽에 띄우는 경고 띠 (가장 중요한 상태라 구석의 작은 글씨로는 부족하다는 피드백)
        readonly FlowLayoutPanel warnBand = new FlowLayoutPanel { Tag = "warn" };
        readonly Button warnStart = new Themer.FlatButton();
        readonly LinkLabel errorLink = new LinkLabel();
        DateTime todaySeen = DateTime.Today;
        readonly Timer refreshTimer = new Timer { Interval = 60000 };
        bool refreshSkipped;   // 최소화해 둔 동안 새로 고침을 건너뜀
        Font titleFont, boldFont;
        // 앱 목록 글자 크기 (Ctrl+휠). 글꼴·아이콘·열 너비를 함께 키운다
        int listZoom = 100;
        Font listFont, listBoldFont;   // 목록 글꼴과 정렬 중인 머리글용 굵은 글꼴
        int baseIconSize;   // 100%일 때 아이콘 크기 (배율 반영)

        /// <summary>처음 보여 줄 기간(0=일 1=주 2=월 3=년, -1=저장값 사용)과 선택할 앱. 화면 확인용 (--view=, --select=).</summary>
        public int InitialView = -1;
        public string InitialSelect;
        public bool InitialFavOnly;   // --favonly (화면 확인용)
        public string InitialSearch;  // --search= (화면 확인용)
        public bool InitialProc;      // --tab=proc (화면 확인용)

        public MainForm(string dataDir)
        {
            this.dataDir = dataDir;
            Text = WindowTitle;
            Font = SystemFonts.MessageBoxFont;
            titleFont = new Font(Font.FontFamily, Font.Size * 1.5f, FontStyle.Bold);
            boldFont = new Font(Font, FontStyle.Bold);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(ScalePx(1080), ScalePx(760));
            MinimumSize = Smallest;
            BackColor = theme.Back;
            ForeColor = theme.Text;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            baseIconSize = ScalePx(16);
            iconStore = new IconStore(dataDir);
            icons = new IconCache(baseIconSize, iconStore);
            images.ImageSize = new Size(baseIconSize, baseIconSize);

            BuildLayout();
            BuildMenu();
            Themer.Apply(this, theme);
            refreshTimer.Tick += (s, e) =>
            {
                // 최소화해 둔 동안은 쉰다: 새로 고칠 때마다 기록 프로그램이 디스크에 쓴다. 되돌리면 바로 새로 고친다 (OnResize)
                if (WindowState == FormWindowState.Minimized) refreshSkipped = true;
                else RefreshIfCurrent();
            };
            refreshTimer.Start();
            // Windows 라이트·다크 설정이 바뀌면 따라간다
            Microsoft.Win32.UserPreferenceChangedEventHandler onPref = (s, e) =>
            {
                if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
                if (!IsHandleCreated || IsDisposed) return;
                if (Theme.SystemUsesDark() == theme.Dark) return;
                try { BeginInvoke((Action)(() => { if (IsDisposed) return; theme = Theme.FromSystem(); Themer.Apply(this, theme); Themer.TitleBar(this, theme); RefreshData(); })); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += onPref;
            FormClosed += (s, e) =>
            {
                Microsoft.Win32.SystemEvents.UserPreferenceChanged -= onPref;
                refreshTimer.Dispose();
                images.Dispose();
                menu.Dispose();
                if (icons != null) icons.Dispose();
                if (listIcons != null) listIcons.Dispose();
                if (titleFont != null) titleFont.Dispose();
                if (boldFont != null) boldFont.Dispose();
                if (listFont != null) listFont.Dispose();
                if (listBoldFont != null) listBoldFont.Dispose();
            };
            // 지난번 창 상태 (위치·크기·탭·정렬·필터). 화면 밖이면 무시
            prefs = UiPrefs.Load(dataDir);
            FitToScreen = !prefs.HasBounds || prefs.Dpi != DeviceDpi;
            if (prefs.HasBounds)
            {
                var r = new Rectangle(prefs.X, prefs.Y, FromSaved(prefs.W), FromSaved(prefs.H));
                foreach (var scr in Screen.AllScreens)
                    if (scr.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y + 10, 120, 40)))
                    {
                        StartPosition = FormStartPosition.Manual;
                        Bounds = r;
                        break;
                    }
            }
            normalDpi = DeviceDpi;
            if (prefs.Maximized) WindowState = FormWindowState.Maximized;
            sortCol = prefs.SortCol;
            sortAsc = prefs.SortAsc;
            if (sortCol == 2 && !prefs.ShowRunning) { sortCol = 1; sortAsc = false; }   // 숨긴 열로 정렬돼 있지 않게
            SetListZoom(prefs.ListZoom);
            FormClosing += (s, e) =>
            {
                if (uninstalled) return;
                SavePrefs();
                if (catalog != null) iconStore.Save(catalog.Info.Values.Select(a => a.Path));
            };

            Load += (s, e) =>
            {
                Themer.TitleBar(this, theme);
                ActiveControl = list;   // 처음 포커스는 목록에 (검색칸에 두면 테두리가 튄다. Ctrl+F로 검색)
                // 상세 패널: 창 폭의 30% (배율 반영 240–330px). 저장한 경계가 지금 창에 맞으면 그대로
                int detailMin = ScalePx(240), detailMax = ScalePx(330), listMin = ScalePx(300);
                int detailW = Math.Max(detailMin, Math.Min(detailMax, split.Width * 3 / 10));
                if (split.Width > 50)
                {
                    int saved = FromSaved(prefs.Split);
                    int target = saved >= listMin && saved <= split.Width - detailMin ? saved : Math.Max(listMin, split.Width - detailW);
                    split.SplitterDistance = Math.Max(25, Math.Min(split.Width - 25, target));
                }
                loading = true;
                try
                {
                    showHiddenBox.Checked = prefs.ShowHidden;
                    favOnlyBox.Checked = InitialFavOnly || prefs.FavOnly;
                    runningBox.Checked = prefs.ShowRunning;
                    int view = InitialView >= 0 ? InitialView : prefs.Period;
                    if (view > 0 && view < 4) tabs[view].Checked = true;
                    if (InitialSearch != null) searchBox.Text = InitialSearch;
                    if (InitialProc) procTab.Checked = true;
                }
                finally { loading = false; }
                RefreshData();
                if (InitialSelect != null) SelectKey(InitialSelect);
            };
        }

        readonly UiPrefs prefs;

        /// <summary>지난번에 저장한 픽셀 값을 지금 배율로: 배율을 바꾸거나 다른 모니터에서 열어도 창에 보이는 양이 같다.</summary>
        int FromSaved(int px) { return (int)Math.Round(px * (double)DeviceDpi / prefs.Dpi); }

        int normalDpi;      // RestoreBounds를 잰 배율: 최대화한 창을 배율이 다른 모니터로 옮겨도 RestoreBounds는 그대로다

        void SavePrefs()
        {
            bool normal = WindowState == FormWindowState.Normal;
            var b = normal ? Bounds : RestoreBounds;
            prefs.X = b.X; prefs.Y = b.Y; prefs.W = b.Width; prefs.H = b.Height;
            prefs.Dpi = normal ? DeviceDpi : normalDpi;
            prefs.Maximized = WindowState == FormWindowState.Maximized;
            prefs.Split = (int)Math.Round(split.SplitterDistance * (double)prefs.Dpi / DeviceDpi);
            prefs.Period = (int)(yearBeforeProc && procMode ? Period.Year : period);
            prefs.SortCol = sortCol;
            prefs.SortAsc = sortAsc;
            prefs.ShowHidden = showHidden;
            prefs.FavOnly = favOnly;
            prefs.ShowRunning = showRunning;
            prefs.ListZoom = listZoom;
            prefs.Save(dataDir);
        }

        int ScalePx(int px) { return UiScale.Px(this, px); }

        Size Smallest { get { return new Size(Math.Min(ScalePx(780), 960), Math.Min(ScalePx(596), 716)); } }

        protected override void Rescaled(double ratio)
        {
            MinimumSize = Smallest;
            var oldTitle = titleFont; var oldBold = boldFont; var oldIcons = icons;
            titleFont = new Font(Font.FontFamily, Font.Size * 1.5f, FontStyle.Bold);
            boldFont = new Font(Font, FontStyle.Bold);
            periodLabel.Font = boldFont;
            detail.TitleFont = titleFont; detail.HeaderFont = boldFont;
            baseIconSize = ScalePx(16);
            icons = new IconCache(baseIconSize, iconStore);
            ApplyListIcons();
            ApplyListFont();
            ScaleColumns(ratio);
            split.SetRight((int)Math.Round(split.Panel2.Width * ratio));
            periodWidth.Clear();   // 기간 글자 칸 너비는 글꼴 크기에 따라 다시 잰다
            if (proc != null) proc.Rescale(ratio, titleFont, boldFont);
            RefreshData();         // 하단 그래프 높이와 상세 패널도 새 배율로
            oldIcons.Dispose(); oldTitle.Dispose(); oldBold.Dispose();
        }

        /// <summary>목록 열의 너비를 같은 비율로 바꾼다. 이름 열과 좁은 창의 비율 열은 FitNameColumn이 다시 정한다.</summary>
        void ScaleColumns(double ratio)
        {
            int running = (int)Math.Round(runningColWidth * ratio), share = (int)Math.Round(ratioColWidth * ratio);
            fittingColumns = true;
            try { for (int i = 1; i < list.Columns.Count; i++) list.Columns[i].Width = (int)Math.Round(list.Columns[i].Width * ratio); }
            finally { fittingColumns = false; }
            runningColWidth = running; ratioColWidth = share;      // 열을 바꾸는 동안의 알림이 덮어쓴 값 대신
            FitNameColumn();
        }

        /// <summary>앱 목록 글자 크기를 바꾼다 (80–200%, 10% 단위). 열 너비도 같은 비율로 키우거나 줄인다.</summary>
        void SetListZoom(int zoom)
        {
            zoom = UiPrefs.ClampZoom(zoom);
            if (zoom == listZoom && listFont != null) return;
            double r = (double)zoom / listZoom;
            listZoom = zoom;
            list.BeginUpdate();   // 글꼴·아이콘·열 너비를 다 바꾼 뒤 한 번만 그린다
            ApplyListFont();
            ApplyListIcons();
            ScaleColumns(r);
            list.EndUpdate();
        }

        void ApplyListFont()
        {
            var old = listFont; var oldBold = listBoldFont;
            listFont = new Font(Font.FontFamily, Font.Size * listZoom / 100f, Font.Style);
            listBoldFont = new Font(listFont, FontStyle.Bold);
            list.Font = listFont;
            if (proc != null) proc.SetListFont(listFont, listBoldFont, images);
            ratioTextWidth = 0;
            if (list.IsHandleCreated) list.Invalidate(true);   // 머리글도 다시 그린다
            if (old != null) old.Dispose();
            if (oldBold != null) oldBold.Dispose();
        }

        /// <summary>아이콘(과 줄 높이를 정하는 ImageList)을 목록 글자 크기에 맞춘다.</summary>
        /// 상세 패널·타임라인·앱 색 계산이 쓰는 icons는 그대로 두고, 100%가 아닐 때만 목록 전용 캐시를 따로 둔다
        /// (같은 캐시의 크기를 바꾸면 아이콘에서 뽑는 앱 색이 달라질 수 있다).
        void ApplyListIcons()
        {
            int size = Math.Max(8, (int)Math.Round(baseIconSize * listZoom / 100.0));
            var old = listIcons;
            listIcons = size == baseIconSize ? null : new IconCache(size, iconStore);
            if (images.ImageSize.Width != size) images.ImageSize = new Size(size, size);
            if (old != null) old.Dispose();
        }

        IconCache listIcons;
        IconCache ListIcons { get { return listIcons ?? icons; } }

    }
}

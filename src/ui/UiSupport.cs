using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 앱 목록. 혼자 선택된 줄을 한 번 더 누르면 선택을 푼다 (목록이 꽉 차 빈 공간을 누를 수 없을 때도 취소할 수 있게).
    /// 누르는 즉시 푼다. 그 누름이 빠르게 두 번 누르기(이름 바꾸기)의 첫 번째였으면, 두 번째 누름(WM_LBUTTONDBLCLK)에서
    /// 그 줄을 다시 선택한 뒤 기본 처리에 넘겨 이름 바꾸기가 열리게 한다. (전에는 더블클릭 시간만큼 기다렸다 풀어 굼떴다)
    /// 이미 선택된 줄의 누름은 기본 처리에 넘기지 않는다: 기본 목록은 그때 더블클릭 시간 뒤에 그 줄을 다시 선택해
    /// 여기서 푼 선택을 되돌린다 (끌어 놓기·이름 편집용 동작이라 이 목록에는 필요 없다).
    /// </summary>
    sealed class AppListView : ListView
    {
        const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONDBLCLK = 0x0203;
        ListViewItem justCleared;   // 방금 눌러서 선택을 푼 줄 (더블클릭이면 되살린다)
        int clearedAt;

        /// <summary>이 자리를 누르면 선택을 풀지 않는다 (예: 즐겨찾기 별).</summary>
        public Func<ListViewItem, int, bool> KeepSelectionAt;

        public AppListView()
        {
            // 1분마다 새로 고칠 때 지웠다 다시 그리는 깜빡임을 없앤다 (LVS_EX_DOUBLEBUFFER)
            DoubleBuffered = true;
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
        const int WM_NCCALCSIZE = 0x0083, GWL_STYLE = -16, WS_HSCROLL = 0x00100000;

        protected override void WndProc(ref Message m)
        {
            // 가로 스크롤바는 쓰지 않는다: 이름 열을 늘 목록 폭에 맞추는데도, 세로 스크롤바가 생긴 뒤 목록이
            // 가로 스크롤바를 다시 계산하지 않아 쓸모없는 (다크 테마에서도 밝은) 가로 막대가 남았다
            if (m.Msg == WM_NCCALCSIZE && IsHandleCreated)
            {
                int style = GetWindowLong(Handle, GWL_STYLE);
                if ((style & WS_HSCROLL) != 0) SetWindowLong(Handle, GWL_STYLE, style & ~WS_HSCROLL);
            }
            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
            {
                int lp = m.LParam.ToInt32();
                int x = (short)(lp & 0xFFFF), y = (short)((lp >> 16) & 0xFFFF);
                var item = HitTest(new Point(x, y)).Item;
                if (m.Msg == WM_LBUTTONDOWN)
                {
                    justCleared = null;
                    bool soleSelected = item != null && item.Selected && SelectedItems.Count == 1
                        && (ModifierKeys & (Keys.Control | Keys.Shift)) == 0;
                    if (soleSelected && (KeepSelectionAt == null || !KeepSelectionAt(item, x)))
                    {
                        if (!Focused) Focus();
                        SelectedItems.Clear();
                        justCleared = item;
                        clearedAt = Environment.TickCount;
                        return;
                    }
                }
                else
                {
                    // 방금 푼 줄을 빠르게 한 번 더 눌렀다 → 더블클릭: 선택을 되살려 이름 바꾸기로
                    if (justCleared != null && item == justCleared && !justCleared.Selected
                        && unchecked(Environment.TickCount - clearedAt) <= SystemInformation.DoubleClickTime)
                    {
                        justCleared.Selected = true;
                        justCleared.Focused = true;
                    }
                    justCleared = null;
                }
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>컨트롤 다시 그리기를 잠시 멈췄다 한 번에 그린다 (자식 컨트롤을 지우고 새로 만드는 동안 깜빡이지 않게).</summary>
    static class Redraw
    {
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int WM_SETREDRAW = 0x000B;

        public static void Run(Control c, Action action)
        {
            bool off = c.IsHandleCreated && c.Visible;
            if (off) SendMessage(c.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try { action(); }
            finally
            {
                if (off)
                {
                    SendMessage(c.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    c.Invalidate(true);
                }
            }
        }
    }

    /// <summary>
    /// 목록 머리글에 마우스를 올리면 그 열의 뜻을 풍선 도움말로 보여 준다 ("활성 시간"과 "실행 시간"이 무엇이 다른지 등).
    /// 머리글은 목록과 다른 창이라 목록의 마우스 이벤트로는 알 수 없어 머리글 창 메시지를 직접 본다.
    /// </summary>
    sealed class HeaderTips : NativeWindow, IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

        readonly ListView list;
        readonly string[] texts;
        readonly ToolTip tip = new ToolTip { AutoPopDelay = 15000 };
        int shown = -1;
        bool tracking;

        public HeaderTips(ListView list, string[] texts)
        {
            this.list = list;
            this.texts = texts;
            if (list.IsHandleCreated) Attach();
            list.HandleCreated += (s, e) => Attach();
            list.HandleDestroyed += (s, e) => { tracking = false; shown = -1; if (Handle != IntPtr.Zero) ReleaseHandle(); };
        }

        void Attach()
        {
            IntPtr header = SendMessage(list.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero && Handle == IntPtr.Zero) AssignHandle(header);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0200 /*WM_MOUSEMOVE*/)
            {
                if (!tracking)
                {
                    var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)), dwFlags = 0x2 /*TME_LEAVE*/, hwndTrack = m.HWnd };
                    tracking = TrackMouseEvent(ref t);
                }
                int x = (short)(m.LParam.ToInt64() & 0xFFFF), col = -1, left = 0;
                for (int i = 0; i < list.Columns.Count; i++)
                {
                    int w = list.Columns[i].Width;
                    if (x >= left && x < left + w) { col = i; break; }
                    left += w;
                }
                if (col != shown)
                {
                    shown = col;
                    if (col >= 0 && col < texts.Length && !string.IsNullOrEmpty(texts[col]))
                        tip.Show(texts[col], list, Math.Max(0, left), list.Font.Height + 10, 15000);
                    else tip.Hide(list);
                }
            }
            else if (m.Msg == 0x02A3 /*WM_MOUSELEAVE*/)
            {
                tracking = false;
                shown = -1;
                tip.Hide(list);
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            tip.Dispose();
            if (Handle != IntPtr.Zero) ReleaseHandle();
        }
    }

    /// <summary>
    /// 목록의 마지막 줄 아래 빈 곳을 배경색으로 덮는다. Windows 목록은 줄이 없는 아래쪽까지 열 구분선을 그려
    /// 앱이 몇 개 없을 때 빈 칸이 지저분해 보인다는 피드백 (그리기는 Windows가 하므로 그린 뒤에 덮는다).
    /// </summary>
    sealed class ListFiller : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        readonly ListView list;
        readonly Func<Color> back;

        public ListFiller(ListView list, Func<Color> back)
        {
            this.list = list;
            this.back = back;
            if (list.IsHandleCreated) AssignHandle(list.Handle);
            list.HandleCreated += (s, e) => { if (Handle == IntPtr.Zero) AssignHandle(list.Handle); };
            list.HandleDestroyed += (s, e) => ReleaseHandle();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F /*WM_PAINT*/) return;
            try
            {
                int top;
                if (list.Items.Count > 0)
                    top = list.Items[list.Items.Count - 1].Bounds.Bottom;
                else
                {
                    // 줄이 없으면 머리글 바로 아래부터
                    IntPtr header = SendMessage(list.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
                    RECT r;
                    top = header != IntPtr.Zero && GetWindowRect(header, out r) ? r.B - r.T : 0;
                }
                var client = list.ClientRectangle;
                if (top >= client.Bottom) return;
                using (var g = Graphics.FromHwnd(list.Handle))
                using (var b = new SolidBrush(back()))
                    g.FillRectangle(b, 0, top, client.Width, client.Bottom - top);
            }
            catch { }
        }
    }

    /// <summary>시간 표시 형식.</summary>
    static class Fmt
    {
        /// <summary>목록·요약용: "3시간 25분", 1분 미만은 "1분 미만".</summary>
        public static string Short(double sec)
        {
            if (sec <= 0) return "0분";
            if (sec < 60) return "1분 미만";
            long m = (long)(sec / 60), h = m / 60;
            m %= 60;
            if (h == 0) return m + "분";
            return m == 0 ? h + "시간" : h + "시간 " + m + "분";
        }

        /// <summary>상세·툴팁용: "3시간 25분 12초".</summary>
        public static string Long(double sec)
        {
            long s = (long)Math.Round(Math.Max(0, sec));
            long h = s / 3600, m = s % 3600 / 60, ss = s % 60;
            if (h > 0) return h + "시간 " + m + "분 " + ss + "초";
            if (m > 0) return m + "분 " + ss + "초";
            return ss + "초";
        }

        public static string Pct(double ratio) { return (ratio * 100).ToString("0.0") + "%"; }

        public static string Clock(DateTime t) { return t.ToString("HH:mm"); }
    }

    /// <summary>화면 색. 5단계에서 다크 모드 색을 추가한다.</summary>
    sealed class Theme
    {
        public Color Back, Panel, Text, Subtle, Border, Grid, Accent, Track;
        public bool Dark;

        /// <summary>Windows 설정(앱 모드: 라이트/다크)을 따른다.</summary>
        /// <summary>화면 확인용 강제 지정 (--theme=dark|light). null이면 시스템 설정.</summary>
        public static string Forced;

        public static Theme FromSystem()
        {
            if (Forced == "dark") return DarkTheme();
            if (Forced == "light") return Light();
            return SystemUsesDark() ? DarkTheme() : Light();
        }

        public static bool SystemUsesDark()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = key == null ? null : key.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        public static Theme DarkTheme()
        {
            return new Theme
            {
                Dark = true,
                Back = Hex(0x1a1a19), Panel = Hex(0x232322), Text = Hex(0xf0efec),
                Subtle = Hex(0xc3c2b7), Border = Hex(0x383835),
                Grid = Hex(0x2c2c2a), Accent = Hex(0x3987e5), Track = Hex(0x2c2c2a)
            };
        }

        public static Theme Light()
        {
            return new Theme
            {
                Back = Hex(0xfcfcfb), Panel = Hex(0xf9f9f7), Text = Hex(0x0b0b0b),
                Subtle = Hex(0x52514e), Border = Hex(0xe1e0d9),
                Grid = Hex(0xe1e0d9), Accent = Hex(0x2a78d6), Track = Hex(0xf0efec)
            };
        }

        // 검증된 8색 범주 팔레트 (색각 이상 구분 확인된 순서). 앱마다 처음 기록된 순서로 고정 배정한다
        // (색은 순위가 아니라 앱을 따라간다). 9번째부터는 다시 돌므로 범례·툴팁이 항상 이름을 함께 보여 준다.
        static readonly Color[] LightPalette =
        {
            Hex(0x2a78d6), Hex(0xeb6834), Hex(0x1baf7a), Hex(0xeda100), Hex(0xe87ba4), Hex(0x008300), Hex(0x6250d6), Hex(0xe34948)
        };
        static readonly Color[] DarkPalette =
        {
            Hex(0x3987e5), Hex(0xd95926), Hex(0x199e70), Hex(0xc98500), Hex(0xd55181), Hex(0x0ca30c), Hex(0x9085e9), Hex(0xe66767)
        };

        static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        /// <summary>앱 구별용 색 목록 (테마별).</summary>
        public Color[] Palette { get { return Dark ? DarkPalette : LightPalette; } }

        /// <summary>색 슬롯 배정 기준 팔레트 (라이트·다크 전환에도 슬롯이 바뀌지 않도록 고정).</summary>
        public static Color[] ReferencePalette { get { return LightPalette; } }

        /// <summary>색 슬롯 번호(처음 기록된 순서)로 색을 고른다.</summary>
        public Color SlotColor(int slot)
        {
            var p = Dark ? DarkPalette : LightPalette;
            return p[((slot % p.Length) + p.Length) % p.Length];
        }
    }

    /// <summary>앱 아이콘. exe에서 꺼내고, 못 꺼내면 기본 아이콘.</summary>
    sealed class IconCache : IDisposable
    {
        readonly Dictionary<string, Image> cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly int size;
        readonly Image fallback;

        public IconCache(int size)
        {
            this.size = size;
            fallback = Scale(SystemIcons.Application.ToBitmap());
        }

        public void Dispose()
        {
            foreach (var img in cache.Values)
                if (img != null && img != fallback) img.Dispose();
            cache.Clear();
            if (fallback != null) fallback.Dispose();
        }

        public Image Get(string key, string path)
        {
            Image img;
            if (cache.TryGetValue(key, out img)) return img;
            img = null;
            try
            {
                if (key == AppResolver.DesktopId) img = Scale(ShellIcon(34));              // shell32 34 = 바탕화면
                else if (key == "::hidden") img = Scale(ShellIcon(4));                     // shell32 4 = 폴더 (숨긴 앱 모음)
                else if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    using (var ico = Icon.ExtractAssociatedIcon(path)) img = Scale(ico.ToBitmap());
                }
            }
            catch { }
            if (img == null) img = fallback;
            cache[key] = img;
            return img;
        }

        readonly Dictionary<string, double> hues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 아이콘에서 가장 많이 쓰인 색의 색상(0–360°). 투명·흰색·회색·검정 픽셀은 빼고, 채도가 높은 픽셀을 10° 칸으로 모아
        /// 가장 큰 칸을 고른다. 색 있는 픽셀이 거의 없는 아이콘(메모장 같은 무채색)이면 NaN.
        /// </summary>
        public double DominantHue(string key, string path)
        {
            double h;
            if (hues.TryGetValue(key, out h)) return h;
            h = double.NaN;
            var bmp = Get(key, path) as Bitmap;
            if (bmp != null && bmp != fallback)
            {
                var bins = new double[36];
                double colorful = 0; int opaque = 0;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (c.A < 128) continue;
                        opaque++;
                        int mn = Math.Min(c.R, Math.Min(c.G, c.B)), mx = Math.Max(c.R, Math.Max(c.G, c.B));
                        float v = mx / 255f;
                        double sv = mx == 0 ? 0 : (mx - mn) / (double)mx;   // HSV 채도
                        if (sv < 0.35 || v < 0.25) continue;
                        double w = sv * v;
                        bins[(int)(c.GetHue() / 10) % 36] += w;
                        colorful += w;
                    }
                if (opaque > 0 && colorful >= opaque * 0.08)
                {
                    int best = 0;
                    for (int i = 1; i < 36; i++) if (bins[i] > bins[best]) best = i;
                    h = best * 10 + 5;
                }
            }
            hues[key] = h;
            return h;
        }

        Image Scale(Image src)
        {
            if (src == null) return null;
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, size, size);
            }
            src.Dispose();
            return bmp;
        }

        static Image ShellIcon(int index)
        {
            IntPtr large, small;
            if (ExtractIconEx(Path.Combine(Environment.SystemDirectory, "shell32.dll"), index, out large, out small, 1) == 0) return null;
            try { return Icon.FromHandle(large).ToBitmap(); }
            finally { DestroyIcon(large); DestroyIcon(small); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    }

    /// <summary>ListView 머리글에 정렬 화살표를 표시한다.</summary>
    static class SortArrow
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct HDITEM
        {
            public uint mask; public int cxy; public IntPtr pszText; public IntPtr hbm; public int cchTextMax;
            public int fmt; public IntPtr lParam; public int iImage; public int iOrder; public uint type; public IntPtr pvFilter; public uint state;
        }
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "SendMessage")] static extern IntPtr SendHd(IntPtr h, uint msg, IntPtr w, ref HDITEM l);

        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr rect, bool erase);

        /// <summary>머리글을 직접 그릴 때(OwnerDraw) 정렬이 바뀌면 다시 그리게 한다.</summary>
        public static void RepaintHeader(ListView lv)
        {
            IntPtr header = SendMessage(lv.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) InvalidateRect(header, IntPtr.Zero, true);
        }

        public static void Set(ListView lv, int column, bool ascending)
        {
            IntPtr header = SendMessage(lv.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < lv.Columns.Count; i++)
            {
                var item = new HDITEM { mask = 0x4 /*HDI_FORMAT*/ };
                SendHd(header, 0x120B /*HDM_GETITEMW*/, (IntPtr)i, ref item);
                item.fmt &= ~(0x400 | 0x200);
                if (i == column) item.fmt |= ascending ? 0x400 /*HDF_SORTUP*/ : 0x200 /*HDF_SORTDOWN*/;
                SendHd(header, 0x120C /*HDM_SETITEMW*/, (IntPtr)i, ref item);
            }
        }
    }
}

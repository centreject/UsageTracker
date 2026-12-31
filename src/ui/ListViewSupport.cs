using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 앱 목록. 혼자 선택된 줄을 한 번 더 누르면 선택을 푼다 (목록이 꽉 차 빈 공간을 누를 수 없을 때도 취소할 수 있게).
    /// 누르는 즉시 푼다. 그 누름이 빠르게 두 번 누르기(이름 바꾸기)의 첫 번째였으면, 두 번째 누름(WM_LBUTTONDBLCLK)에서
    /// 그 줄을 다시 선택한 뒤 기본 처리에 넘겨 이름 바꾸기가 열리게 한다.
    /// </summary>
    sealed class AppListView : ListView
    {
        const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONDBLCLK = 0x0203;
        const int WM_NCCALCSIZE = 0x0083, WS_HSCROLL = 0x00100000;
        ListViewItem justCleared;   // 방금 눌러서 선택을 푼 줄 (더블클릭이면 되살린다)
        int clearedAt;

        /// <summary>이 자리를 누르면 선택을 풀지 않는다 (예: 즐겨찾기 별).</summary>
        public Func<ListViewItem, int, bool> KeepSelectionAt;

        /// <summary>줄 하나를 통째로 그린다 (줄 번호). DrawSubItem은 칸마다 Graphics를 새로 만들고 Windows와 여러 번 오가서, 그 비용이 그리기의 절반을 넘었다.</summary>
        public Action<Graphics, int> DrawRow;

        [StructLayout(LayoutKind.Sequential)] struct NMHDR { public IntPtr From, Id; public int Code; }
        [StructLayout(LayoutKind.Sequential)] struct NMCUSTOMDRAW { public NMHDR Hdr; public int Stage; public IntPtr Dc; public Native.RECT Rc; public IntPtr Item; }

        /// <summary>목록이 보낸 그리기 알림(NM_CUSTOMDRAW)이면 직접 처리하고 true. 머리글의 알림은 여기로 오지 않는다 (DrawColumnHeader).</summary>
        bool CustomDraw(ref Message m)
        {
            if (Marshal.ReadInt32(m.LParam, 2 * IntPtr.Size) != -12 /*NM_CUSTOMDRAW*/) return false;
            var d = (NMCUSTOMDRAW)Marshal.PtrToStructure(m.LParam, typeof(NMCUSTOMDRAW));
            if (d.Stage == 0x1 /*CDDS_PREPAINT*/) { m.Result = (IntPtr)0x20 /*CDRF_NOTIFYITEMDRAW*/; return true; }
            if (d.Stage != 0x10001 /*CDDS_ITEMPREPAINT*/) return false;
            using (var g = Graphics.FromHdc(d.Dc)) DrawRow(g, (int)d.Item);
            m.Result = (IntPtr)0x4 /*CDRF_SKIPDEFAULT*/;
            return true;
        }

        public AppListView()
        {
            // 1분마다 새로 고칠 때 지웠다 다시 그리는 깜빡임을 없앤다 (LVS_EX_DOUBLEBUFFER)
            DoubleBuffered = true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x204E /*WM_REFLECT + WM_NOTIFY*/ && DrawRow != null && CustomDraw(ref m)) return;
            // 가로 스크롤바는 쓰지 않는다: 이름 열을 늘 목록 폭에 맞추는데도, 세로 스크롤바가 생긴 뒤 목록이
            // 가로 스크롤바를 다시 계산하지 않아 쓸모없는 (다크 테마에서도 밝은) 가로 막대가 남았다
            if (m.Msg == WM_NCCALCSIZE && IsHandleCreated)
            {
                int style = Native.GetWindowLong(Handle, Native.GWL_STYLE);
                if ((style & WS_HSCROLL) != 0) Native.SetWindowLong(Handle, Native.GWL_STYLE, style & ~WS_HSCROLL);
            }
            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK)
            {
                long lp = m.LParam.ToInt64();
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
                        && unchecked((uint)(Environment.TickCount - clearedAt)) <= (uint)SystemInformation.DoubleClickTime)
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

    /// <summary>
    /// 목록 머리글에 마우스를 올리면 그 열의 뜻을 풍선 도움말로 보여 준다 ("활성 시간"과 "실행 시간"이 무엇이 다른지 등).
    /// 머리글은 목록과 다른 창이라 목록의 마우스 이벤트로는 알 수 없어 머리글 창 메시지를 직접 본다.
    /// </summary>
    sealed class HeaderTips : NativeWindow, IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);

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
            IntPtr header = Native.SendMessage(list.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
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
                    IntPtr header = Native.SendMessage(list.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
                    Native.RECT r;
                    top = header != IntPtr.Zero && Native.GetWindowRect(header, out r) ? r.Bottom - r.Top : 0;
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

    /// <summary>ListView 머리글(OwnerDraw)을 다시 그리게 한다.</summary>
    static class SortArrow
    {
        /// <summary>머리글을 직접 그릴 때(OwnerDraw) 정렬이 바뀌면 다시 그리게 한다.</summary>
        public static void RepaintHeader(ListView lv)
        {
            IntPtr header = Native.SendMessage(lv.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) Native.InvalidateRect(header, IntPtr.Zero, true);
        }
    }
}

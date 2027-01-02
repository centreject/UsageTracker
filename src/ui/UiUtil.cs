using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 이 앱의 창들. 처음 뜰 때 자식 컨트롤 자리까지 바탕색으로 칠한다. 원래 창은 자식 자리를 비워 두고 칠하는데,
    /// 글자·목록·그래프는 제 차례에 그려지기 전까지 그 자리가 흰색이라 다크 테마에서 흰 칸이 늘어선 화면이 먼저 보였다.
    /// </summary>
    class ThemedForm : Form
    {
        /// <summary>창이 한 번 나타난 뒤 true.</summary>
        protected bool Opened;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((Action)(() => Opened = true));   // 창을 띄우고 처음 메시지를 처리할 때. Shown은 Load에서 오류가 나면 오지 않는다
        }

        /// <summary>
        /// 배율이 다른 모니터로 옮겼을 때. 글꼴·자리·여백은 WinForms가 맞춘다. 맞추지 않는 것(직접 정한 글꼴과 픽셀 값, 목록 열, 나눈 경계)은
        /// 그 뒤에 Rescaled에서 맞춘다: 먼저 맞추면 WinForms가 한 번 더 키우고, 창 글꼴은 아직 전 배율이다.
        /// </summary>
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (e.DeviceDpiOld == e.DeviceDpiNew) return;
            MinimumSize = Size.Empty;   // 배율이 작은 모니터로 옮기면 WinForms가 그때의 크기를 최소 크기로 남긴다
            Rescaled((double)e.DeviceDpiNew / e.DeviceDpiOld);
        }

        /// <summary>WinForms가 새 배율에 맞춘 뒤 (새 배율 ÷ 전 배율).</summary>
        protected virtual void Rescaled(double ratio) { }

        /// <summary>크기를 사용자가 정한 것이 아니면 true: 화면보다 크면 줄여서 연다.</summary>
        internal bool FitToScreen;

        protected override void OnLoad(EventArgs e)
        {
            int dpi = DeviceDpi;
            try { dpi = Native.GetDpiForWindow(Handle); } catch (EntryPointNotFoundException) { }   // Windows 10 1607부터
            if (dpi > 0 && dpi != DeviceDpi) MatchMonitor(dpi);
            if (FitToScreen && WindowState == FormWindowState.Normal) Bounds = UiScale.Inside(Bounds, Screen.FromHandle(Handle).WorkingArea);
            base.OnLoad(e);
        }

        /// <summary>
        /// 주 모니터와 배율이 다른 모니터에 열린 창을 그 배율에 맞춘다. WinForms는 창을 주 모니터 배율로 만든 채 두는데, 안의 컨트롤은
        /// 그 모니터의 배율로 알고 있어 크기가 뒤섞인다: 옮겨 온 창이 받는 메시지를 직접 보낸다.
        /// </summary>
        internal void MatchMonitor(int dpi)
        {
            double k = (double)dpi / DeviceDpi;
            FitToScreen = true;
            ScaleOwnFonts(this, (float)k);
            var r = new Native.RECT { Left = Left, Top = Top, Right = Left + (int)Math.Round(Width * k), Bottom = Top + (int)Math.Round(Height * k) };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(r));
            try { Marshal.StructureToPtr(r, p, false); Native.SendMessage(Handle, 0x02E0 /*WM_DPICHANGED*/, (IntPtr)(dpi | dpi << 16), p); }
            finally { Marshal.FreeHGlobal(p); }
            TellChildren(this);
            if (StartPosition == FormStartPosition.CenterScreen) CenterToScreen();
            else if (StartPosition == FormStartPosition.CenterParent) CenterToParent();
        }

        /// <summary>따로 정한 글꼴(제목 등). 창 글꼴을 물려받는 컨트롤은 창 글꼴이 바뀔 때 따라간다.</summary>
        static void ScaleOwnFonts(Control parent, float k)
        {
            foreach (Control c in parent.Controls)
            {
                ScaleOwnFonts(c, k);
                if (!ReferenceEquals(c.Font, parent.Font)) c.Font = new Font(c.Font.FontFamily, c.Font.Size * k, c.Font.Style);
            }
        }

        static void TellChildren(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c.IsHandleCreated) Native.SendMessage(c.Handle, 0x02E3 /*WM_DPICHANGED_AFTERPARENT*/, IntPtr.Zero, IntPtr.Zero);
                TellChildren(c);
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (Opened || m.Msg != 0x0014 /*WM_ERASEBKGND*/) return;
            IntPtr dc = Native.GetDCEx(Handle, IntPtr.Zero, 0x2 /*DCX_CACHE: 자식 자리를 빼지 않는다*/);
            if (dc == IntPtr.Zero) return;
            using (var g = Graphics.FromHdc(dc)) g.Clear(BackColor);
            Native.ReleaseDC(Handle, dc);
        }
    }

    /// <summary>목록과 상세 패널을 나누는 1픽셀 경계. 창 크기가 바뀌면 왼쪽만 넓어지고, 오른쪽은 정한 폭을 지키며 배율만 따라간다.</summary>
    sealed class ThinSplit : SplitContainer
    {
        int right;      // 정한 폭. 창을 최소화하거나 아주 줄여 자리가 없던 동안에도 기억한다
        bool dragging;

        public ThinSplit()
        {
            Dock = DockStyle.Fill; FixedPanel = FixedPanel.Panel2; SplitterWidth = 1;
            SplitterMoving += (s, e) => dragging = true;      // 직접 끌 때만 온다
            SplitterMoved += (s, e) => { if (dragging) right = Panel2.Width; dragging = false; };
        }

        public void SetRight(int width)
        {
            right = width;
            if (Width > Panel1MinSize + Panel2MinSize + SplitterWidth) SplitterDistance = Math.Max(Panel1MinSize, Width - SplitterWidth - right);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (right > 0 && Panel2.Width != right) SetRight(right);
        }

        /// <summary>WinForms는 오른쪽 폭을 그대로 두고 경계 폭만 배율대로 바꾼다. 1픽셀은 절반이면 0이 되어 오류를 내고 창이 반쯤 맞춰진 채 남는다 (200% → 100%).</summary>
        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            SplitterWidth = 10;
            base.ScaleControl(factor, specified);
            SplitterWidth = 1;
            // 한 번에 두 번 불리기도 한다 (폭을 맞출 때, 나머지를 맞출 때)
            if (right > 0 && (specified & BoundsSpecified.Width) != 0) SetRight((int)Math.Round(right * factor.Width));
        }
    }

    /// <summary>컨트롤 다시 그리기를 잠시 멈췄다 한 번에 그린다 (자식 컨트롤을 지우고 새로 만드는 동안 깜빡이지 않게).</summary>
    static class Redraw
    {
        const uint WM_SETREDRAW = 0x000B;

        public static void Run(Control c, Action action)
        {
            bool off = c.IsHandleCreated && c.Visible;
            if (off) Native.SendMessage(c.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try { action(); }
            finally
            {
                if (off)
                {
                    Native.SendMessage(c.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    c.Invalidate(true);
                }
            }
        }
    }

    /// <summary>
    /// 사용자가 시킨 저장(이름·숨김·설정). 다른 프로그램이 파일을 잡고 있거나 디스크가 가득 차면 실패할 수 있는데,
    /// 전에는 오류 로그에만 남아 바꾼 것이 왜 되돌아왔는지 알 수 없었다. 저장했으면 true, 아니면 이유를 알리고 false.
    /// </summary>
    static class SafeSave
    {
        public static bool Run(Action save, Action<string> tell)
        {
            try { save(); return true; }
            catch (Exception ex)
            {
                ErrorLog.Write("save", ex);
                tell("저장하지 못했습니다. 잠시 뒤 다시 해 주십시오.\n" + ex.Message);
                return false;
            }
        }
    }

    /// <summary>DPI 배율 픽셀 변환 공용 도우미.</summary>
    static class UiScale
    {
        public static int Px(Control c, int px) { return (int)Math.Round(px * c.DeviceDpi / 96.0); }

        /// <summary>
        /// 글꼴 크기에 맞춘 배율 (96 DPI에서 9포인트가 1배). 창을 연 뒤에 만드는 컨트롤(프로세스 탭)에 쓴다:
        /// 컨트롤의 DeviceDpi는 창에 붙기 전까지 주 모니터의 값이라, 창이 배율이 다른 모니터에 있으면 맞지 않는다.
        /// </summary>
        public static double OfFont(Font f) { return f.SizeInPoints / 9 * f.GetHeight() / f.GetHeight(96); }

        /// <summary>창을 작업 영역 안에 들어오게 한다: 크면 줄이고, 벗어나면 옮긴다.</summary>
        public static Rectangle Inside(Rectangle window, Rectangle area)
        {
            int w = Math.Min(window.Width, area.Width), h = Math.Min(window.Height, area.Height);
            return new Rectangle(Math.Max(area.Left, Math.Min(window.X, area.Right - w)), Math.Max(area.Top, Math.Min(window.Y, area.Bottom - h)), w, h);
        }
    }

    /// <summary>시간·비율 표시 형식.</summary>
    static class Fmt
    {
        /// <summary>목록·요약용: "3시간 25분", 1분 미만은 "1분 미만".</summary>
        public static string Short(double sec)
        {
            return SessionFormat.FormatMinutes(sec, "0분", "1분 미만");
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
}

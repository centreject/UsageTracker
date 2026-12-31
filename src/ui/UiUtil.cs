using System;
using System.Drawing;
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

    /// <summary>DPI 배율 픽셀 변환 공용 도우미.</summary>
    static class UiScale
    {
        public static int Px(Control c, int px) { return (int)Math.Round(px * c.DeviceDpi / 96.0); }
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

using System;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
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

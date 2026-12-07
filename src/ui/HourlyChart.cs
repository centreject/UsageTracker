using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 막대그래프 한 계열(전체 또는 선택한 앱). 기본은 시간대별(0–23시), SetBars로 날짜별·월별 추이에도 쓴다.
    /// </summary>
    class HourlyChart : Control
    {
        double[] values = new double[24];
        readonly ToolTip tip = new ToolTip { InitialDelay = 0, ReshowDelay = 0, AutoPopDelay = 10000 };
        int lastHour = -1;
        public Theme Theme = Theme.Light();
        public Color BarColor = Color.Empty;
        public string Caption = "";
        /// <summary>이 번호 앞의 칸은 첫 기록 전 (흐리게). 0 이하면 없음.</summary>
        public int DimBefore;
        /// <summary>막대를 누르면 그 칸 번호(시간대별이면 시). 처리하는 쪽이 없으면 아무 일도 없다.</summary>
        public event Action<int> BarClicked;
        public bool BarsClickable;

        int PadR, PadT, PadB;
        int PadL = 52;   // 세로축 글자 폭에 맞춰 그릴 때마다 다시 정한다
        Font boldFont, boldBase;
        string[] axisLabels, tipLabels;

        public HourlyChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Rescale();
        }

        int S(int v) { return UiScale.Px(this, v); }

        void Rescale()
        {
            PadR = S(12); PadT = S(34); PadB = S(20);   // 위: 제목 줄 아래에 세로축 맨 위 글자
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Rescale(); }

        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Rescale(); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tip.Dispose();
                if (boldFont != null) { boldFont.Dispose(); boldFont = null; boldBase = null; }
            }
            base.Dispose(disposing);
        }

        /// <summary>시간대별(0–23시).</summary>
        public void SetData(double[] hourly, string caption, Color color)
        {
            var axis = new string[24]; var tips = new string[24];
            for (int h = 0; h < 24; h++) { axis[h] = h % 3 == 0 ? h + "시" : null; tips[h] = h + "시–" + (h + 1) + "시"; }
            SetBars(hourly ?? new double[24], axis, tips, caption, color);
        }

        /// <summary>임의 막대: 값, 아래 축 이름(null이면 생략), 툴팁 제목.</summary>
        public void SetBars(double[] vals, string[] axis, string[] tips, string caption, Color color, int dimBefore = 0)
        {
            values = vals; axisLabels = axis; tipLabels = tips;
            DimBefore = dimBefore;
            Caption = caption;
            BarColor = color;
            lastHour = -1;
            tip.Hide(this);
            Invalidate();
        }

        /// <summary>눈금 간격: 최대값을 넘는 보기 좋은 값 (분 단위 또는 시간 단위).</summary>
        static double NiceMax(double max, out double step)
        {
            double[] steps = { 60, 300, 600, 900, 1800, 3600, 7200, 3 * 3600, 6 * 3600, 12 * 3600, 24 * 3600, 48 * 3600, 96 * 3600, 240 * 3600 };
            foreach (var s in steps)
                if (max <= s * 4) { step = s; return Math.Max(s, Math.Ceiling(max / s) * s); }
            step = Math.Ceiling(max / 4 / 3600) * 3600;
            return step * 4;
        }

        static string AxisLabel(double sec)
        {
            if (sec == 0) return "0";
            if (sec % 3600 == 0) return (sec / 3600) + "시간";
            return (sec / 60) + "분";
        }

        RectangleF Plot { get { return new RectangleF(PadL, PadT, Width - PadL - PadR, Height - PadT - PadB); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            double max = 0;
            foreach (var v in values) max = Math.Max(max, v);
            double step;
            double top = NiceMax(Math.Max(max, 1), out step);
            float widest = 0;
            for (double v = 0; v <= top + 0.1; v += step) widest = Math.Max(widest, g.MeasureString(AxisLabel(v), Font).Width);
            PadL = (int)Math.Ceiling(widest) + S(16);   // 세로축 글자가 왼쪽 끝에 붙지 않게
            var plot = Plot;
            if (plot.Width <= 0 || plot.Height <= 0 || values.Length == 0) return;

            // 제목: 세로축 맨 위 글자와 겹치지 않게 위쪽에 따로 (GDI로 그려 굵은 글씨 자간이 벌어지지 않게)
            if (boldFont == null || boldBase != Font)
            {
                if (boldFont != null) boldFont.Dispose();
                boldBase = Font;
                boldFont = new Font(Font, FontStyle.Bold);
            }
            TextRenderer.DrawText(g, Caption, boldFont, new Point(PadL - S(4), S(2)), Theme.Text, TextFormatFlags.NoPrefix);

            // 첫 기록 전 칸: 기록이 없던 날인지 기록을 시작하기 전인지 구분되게 흐린 바탕과 "기록 전"
            float dimWidth = 0;
            if (DimBefore > 0 && values.Length > 0)
            {
                dimWidth = plot.Width / values.Length * Math.Min(DimBefore, values.Length);
                using (var dim = new SolidBrush(Color.FromArgb(Theme.Dark ? 70 : 110, Theme.Track)))
                    g.FillRectangle(dim, plot.Left, plot.Top, dimWidth, plot.Height);
                var tsz = TextRenderer.MeasureText("기록 전", Font);
                if (dimWidth >= tsz.Width + S(8))
                    TextRenderer.DrawText(g, "기록 전", Font, new Rectangle((int)plot.Left, (int)plot.Top, (int)dimWidth, (int)plot.Height), Theme.Subtle,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            // 옅은 가로 눈금선
            using (var grid = new Pen(Theme.Grid))
            using (var mb = new SolidBrush(Theme.Subtle))
            {
                for (double v = 0; v <= top + 0.1; v += step)
                {
                    float y = plot.Bottom - (float)(v / top * plot.Height);
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    string s = AxisLabel(v);
                    var sz = g.MeasureString(s, Font);
                    g.DrawString(s, Font, mb, plot.Left - sz.Width - S(4), y - sz.Height / 2);
                }
                int n = values.Length;
                float bw = plot.Width / n;
                for (int h = 0; h < n; h++)
                {
                    string s = axisLabels != null && h < axisLabels.Length ? axisLabels[h] : null;
                    if (s == null) continue;
                    var sz = g.MeasureString(s, Font);
                    g.DrawString(s, Font, mb, plot.Left + bw * h + bw / 2 - sz.Width / 2, plot.Bottom + S(2));
                }
            }

            // 막대: 2px 간격, 위쪽만 둥글게
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int count = values.Length;
            float w = plot.Width / count;
            float gap = w > S(6) ? 1 : 0;   // 막대 사이 2px 간격 (아주 좁으면 생략)
            using (var b = new SolidBrush(BarColor.IsEmpty ? Theme.Accent : BarColor))
            {
                for (int h = 0; h < count; h++)
                {
                    if (values[h] <= 0) continue;
                    float bh = Math.Max(2, (float)(values[h] / top * plot.Height));
                    float barW = Math.Max(1, Math.Min(w - 2 * gap, S(40)));   // 막대가 몇 개 안 될 때 너무 넓어지지 않게
                    var r = new RectangleF(plot.Left + w * h + (w - barW) / 2, plot.Bottom - bh, barW, bh);
                    FillTopRounded(g, b, r, Math.Min(S(4), Math.Min(r.Width / 2, r.Height)));
                    if (h == lastHour)
                        using (var hl = new SolidBrush(Color.FromArgb(40, Theme.Text))) g.FillRectangle(hl, r);
                }
            }
            if (max <= 0 && DimBefore < values.Length)
                using (var mb = new SolidBrush(Theme.Subtle))
                    g.DrawString("이 기간에는 활성 시간이 없습니다", Font, mb, plot.Left + dimWidth + 8, plot.Top + plot.Height / 2 - 8);
        }

        static void FillTopRounded(Graphics g, Brush b, RectangleF r, float radius)
        {
            if (radius < 1) { g.FillRectangle(b, r); return; }
            using (var path = new GraphicsPath())
            {
                float d = radius * 2;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom);
                path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        int HitBar(Point p)
        {
            var plot = Plot;
            if (plot.Width > 0 && values.Length > 0 && p.X >= plot.Left && p.X < plot.Right && p.Y >= plot.Top - 4 && p.Y <= plot.Bottom)
                return Math.Min(values.Length - 1, (int)((p.X - plot.Left) / (plot.Width / values.Length)));
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitBar(e.Location);
            if (h != lastHour)
            {
                lastHour = h;
                if (h < 0) tip.Hide(this);
                else tip.Show((tipLabels != null && h < tipLabels.Length ? tipLabels[h] : "") + "\n" + (h < DimBefore ? "기록 전" : Fmt.Long(values[h])), this, e.X + 12, e.Y + 16);
                Invalidate();
            }
            Cursor = BarsClickable && h >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e) { lastHour = -1; tip.Hide(this); Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || !BarsClickable || BarClicked == null) return;
            int h = HitBar(e.Location);
            if (h >= 0) BarClicked(h);
        }
    }
}

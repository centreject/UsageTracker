using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>그래프의 바탕: 그때 자리에 있었는지.</summary>
    enum ProcShade : byte { None, NoInput, Away, Paused }

    /// <summary>프로세스 탭의 그래프에 그릴 것. 값이 NaN인 칸은 기록이 없는 곳이라 비워 둔다.</summary>
    sealed class ProcPlot
    {
        public sealed class Line { public string Name; public Color Color; public double[] Values; }

        public string Caption = "", Empty;          // Empty: 그래프 대신 보일 안내
        public int Slots;
        public readonly List<Line> Lines = new List<Line>();
        public bool Bars;                           // 선 대신 막대
        public double[] Dark;                       // 막대 가운데 진하게 칠할 만큼 (자리 비움 중). 있으면 나머지는 옅게
        public double[] Under;                      // 옅게 깔 값 (1시간 평균)
        public ProcShade[] Shades;
        public bool[] Band;                         // 창이 있던 칸 (맨 아래 가는 띠)
        public Func<int, string> Axis;              // 칸 아래 글자 (없으면 null)
        public Func<int, string> Tip;
        public Func<double, string> Value;          // 세로축 글자
        public double Top;                          // 세로축의 끝. 0이면 값에 맞춘다
        public bool ShadeLegend;                    // 바탕색의 뜻을 제목 줄에 함께 적는다
    }

    /// <summary>시간에 따른 선·막대 그래프. 자리 비움·입력 없음은 바탕색으로, 일시정지는 빗금으로 보인다.</summary>
    sealed class ProcChart : Control
    {
        ProcPlot plot = new ProcPlot();
        Theme theme = Theme.Light();
        Font bold, boldBase;
        int hover = -1;
        readonly ToolTip tip = new ToolTip { InitialDelay = 0, ReshowDelay = 0, AutoPopDelay = 10000 };
        RectangleF area;      // 마지막으로 그린 그래프 자리

        public ProcChart() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }

        public Theme Theme { get { return theme; } set { theme = value; Invalidate(); } }

        public void Set(ProcPlot p)
        {
            plot = p;
            if (hover >= p.Slots) { hover = -1; tip.Hide(this); }
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tip.Dispose(); if (bold != null) { bold.Dispose(); bold = null; } }
            base.Dispose(disposing);
        }

        Font scaledFor;
        double scale;
        int S(int v)
        {
            if (scaledFor != Font) { scaledFor = Font; scale = UiScale.OfFont(Font); }
            return (int)Math.Round(v * scale);
        }

        /// <summary>값을 넘는 보기 좋은 눈금 끝: 1·2·5 단위.</summary>
        internal static double NiceTop(double max)
        {
            if (max <= 0) return 1;
            double unit = Math.Pow(10, Math.Floor(Math.Log10(max)));
            foreach (double k in new[] { 1.0, 2, 5, 10 }) if (max <= unit * k * 1.000001) return unit * k;
            return unit * 10;
        }

        static readonly double[] TimeSteps = { 1, 2, 5, 10, 20, 30, 60, 120, 300, 600, 1200, 1800, 3600, 2 * 3600, 5 * 3600, 10 * 3600, 24 * 3600 };

        /// <summary>시간(초) 축의 눈금 끝.</summary>
        internal static double NiceTime(double max)
        {
            foreach (double s in TimeSteps) if (max <= s) return s;
            return Math.Ceiling(max / 36000) * 36000;
        }

        /// <summary>메모리(MB) 축의 눈금 끝. 1GB부터는 GB 단위로 맞춘다.</summary>
        internal static double NiceRam(double max) { return max < 1000 ? NiceTop(max) : NiceTop(max / 1024) * 1024; }

        public static Color ShadeColor(Theme t, ProcShade s)
        {
            return s == ProcShade.Away ? Themer.Mix(t.Back, t.Subtle, t.Dark ? 0.22 : 0.17) : s == ProcShade.NoInput ? Themer.Mix(t.Back, t.Subtle, t.Dark ? 0.12 : 0.09) : t.Back;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(theme.Back);
            if (bold == null || boldBase != Font)
            {
                if (bold != null) bold.Dispose();
                boldBase = Font;
                bold = new Font(Font, FontStyle.Bold);
            }
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            int captionH = TextRenderer.MeasureText(g, "가", bold).Height;
            TextRenderer.DrawText(g, plot.Caption, bold, new Point(S(4), S(2)), theme.Text, flags);
            if (plot.Empty != null || plot.Slots == 0)
            {
                area = RectangleF.Empty;
                TextRenderer.DrawText(g, plot.Empty ?? "", Font, new Rectangle(S(4), captionH + S(4), Width - S(8), Height - captionH - S(4)), theme.Subtle,
                    TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            double top = plot.Top;
            if (top <= 0)
            {
                double max = 0;
                foreach (var l in plot.Lines) foreach (double v in l.Values) if (v > max) max = v;
                if (plot.Under != null) foreach (double v in plot.Under) if (v > max) max = v;
                top = NiceTop(max);
            }
            int left = Math.Max(TextRenderer.MeasureText(g, plot.Value(top), Font).Width, TextRenderer.MeasureText(g, plot.Value(top / 2), Font).Width) + S(6);
            int lineH = TextRenderer.MeasureText(g, "0", Font).Height;
            area = new RectangleF(left, captionH + S(8), Width - left - S(8), Height - captionH - S(8) - lineH - S(4));
            if (area.Width < S(40) || area.Height < S(16)) { area = RectangleF.Empty; return; }

            Legend(g, captionH);
            Shades(g);
            using (var grid = new Pen(theme.Grid))
                for (int i = 0; i <= 2; i++)
                {
                    float y = area.Bottom - area.Height * i / 2;
                    g.DrawLine(grid, area.Left, y, area.Right, y);
                    TextRenderer.DrawText(g, i == 0 ? "0" : plot.Value(top * i / 2), Font, new Rectangle(0, (int)y - lineH / 2, left - S(4), lineH), theme.Subtle, flags | TextFormatFlags.Right);
                }
            AxisLabels(g, flags);

            if (plot.Under != null) Columns(g, plot.Under, top, Themer.Mix(theme.Back, plot.Lines[0].Color, theme.Dark ? 0.3 : 0.22), 0);
            if (plot.Bars)
            {
                int n = plot.Lines.Count;
                for (int i = 0; i < n; i++)
                {
                    var l = plot.Lines[i];
                    Columns(g, l.Values, top, plot.Dark != null ? Themer.Mix(theme.Back, l.Color, 0.45) : l.Color, i);
                }
                if (plot.Dark != null) Columns(g, plot.Dark, top, plot.Lines[0].Color, 0);
            }
            else foreach (var l in plot.Lines) Curve(g, l, top);
            if (plot.Band != null) Bands(g);
            if (hover >= 0)
                using (var p = new Pen(theme.Subtle) { DashStyle = DashStyle.Dot }) { float x = X(hover) + SlotWidth / 2; g.DrawLine(p, x, area.Top, x, area.Bottom); }
        }

        float SlotWidth { get { return area.Width / plot.Slots; } }
        float X(int slot) { return area.Left + SlotWidth * slot; }

        void Legend(Graphics g, int height)
        {
            int x = Width - S(8), box = S(9);
            Action<string, Action<Rectangle>> item = (text, draw) =>
            {
                int w = TextRenderer.MeasureText(g, text, Font).Width;
                if (x - w - box - S(4) < TextRenderer.MeasureText(g, plot.Caption, bold).Width + S(12)) return;      // 좁으면 뒤의 것은 생략 (툴팁에 이름이 나온다)
                x -= w;
                TextRenderer.DrawText(g, text, Font, new Point(x, S(2)), theme.Subtle, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                x -= box + S(2);
                draw(new Rectangle(x, S(2) + (height - box) / 2, box, box));
                x -= S(10);
            };
            if (plot.ShadeLegend)
            {
                Action<string, ProcShade> shade = (text, s) => { if (plot.Shades != null && Array.IndexOf(plot.Shades, s) >= 0) item(text, r => { Shade(g, r, s); using (var p = new Pen(theme.Border)) g.DrawRectangle(p, r); }); };
                shade("일시정지", ProcShade.Paused);
                shade("입력 없음", ProcShade.NoInput);
                shade("자리 비움", ProcShade.Away);
            }
            if (plot.Band != null && Array.IndexOf(plot.Band, true) >= 0) item("창 있음", r => { using (var b = new SolidBrush(theme.Subtle)) g.FillRectangle(b, r.X, r.Bottom - S(3), r.Width, S(3)); });
            if (plot.Lines.Count > 1)
                for (int i = plot.Lines.Count - 1; i >= 0; i--) { var l = plot.Lines[i]; item(l.Name, r => { using (var b = new SolidBrush(l.Color)) g.FillRectangle(b, r); }); }
        }

        void Shade(Graphics g, RectangleF r, ProcShade s)
        {
            if (s == ProcShade.Paused) using (var b = new HatchBrush(HatchStyle.WideUpwardDiagonal, Themer.Mix(theme.Back, theme.Subtle, 0.25), theme.Back)) g.FillRectangle(b, r);
            else using (var b = new SolidBrush(ShadeColor(theme, s))) g.FillRectangle(b, r);
        }

        void Shades(Graphics g)
        {
            if (plot.Shades == null) return;
            for (int i = 0; i < plot.Slots;)
            {
                int end = i;
                while (end < plot.Slots && plot.Shades[end] == plot.Shades[i]) end++;
                if (plot.Shades[i] != ProcShade.None) Shade(g, RectangleF.FromLTRB(X(i), area.Top, X(end), area.Bottom), plot.Shades[i]);
                i = end;
            }
        }

        void Bands(Graphics g)
        {
            using (var b = new SolidBrush(theme.Subtle))
                for (int i = 0; i < plot.Slots;)
                {
                    int end = i;
                    while (end < plot.Slots && plot.Band[end] == plot.Band[i]) end++;
                    if (plot.Band[i]) g.FillRectangle(b, X(i), area.Bottom - S(3), Math.Max(1, X(end) - X(i)), S(3));
                    i = end;
                }
        }

        void AxisLabels(Graphics g, TextFormatFlags flags)
        {
            var at = new List<Rectangle>(); var text = new List<string>();
            for (int i = 0; i < plot.Slots; i++)
            {
                string s = plot.Axis(i);
                if (s == null) continue;
                int w = TextRenderer.MeasureText(g, s, Font).Width;
                at.Add(new Rectangle((int)(X(i) + (plot.Bars && plot.Slots <= 60 ? (SlotWidth - w) / 2 : 0)), (int)area.Bottom + S(2), w, Font.Height));
                text.Add(s);
            }
            // 좁아서 겹치면 둘에 하나, 셋에 하나로 고르게 줄인다
            int step = 1;
            for (int i = 0; i + step < at.Count; i += step) if (at[i].Right > at[i + step].Left) { step++; i = -step; }
            for (int i = 0; i < at.Count; i += step) if (at[i].Right <= Width) TextRenderer.DrawText(g, text[i], Font, at[i].Location, theme.Subtle, flags);
        }

        /// <summary>칸마다 막대. 칸이 픽셀보다 많으면 픽셀마다 가장 큰 값을 그려 짧게 튄 것도 보이게 한다. index는 나란히 세울 때 몇 번째인지.</summary>
        void Columns(Graphics g, double[] values, double top, Color color, int index)
        {
            int side = plot.Bars && plot.Dark == null ? plot.Lines.Count : 1;
            float w = SlotWidth;
            using (var b = new SolidBrush(color))
            {
                if (w < 1.5f)
                {
                    int px = (int)area.Width;
                    for (int x = 0; x < px; x++)
                    {
                        double max = 0;
                        for (int i = (int)((long)x * plot.Slots / px); i <= ((long)(x + 1) * plot.Slots - 1) / px && i < plot.Slots; i++) if (values[i] > max) max = values[i];
                        if (max > 0) { float h = Math.Max(1, (float)(Math.Min(max, top) / top * area.Height)); g.FillRectangle(b, area.Left + x, area.Bottom - h, 1, h); }
                    }
                    return;
                }
                float gap = plot.Slots <= 60 ? Math.Min(S(3), w / 6) : 0, bar = Math.Min((w - 2 * gap) / side, S(26));
                for (int i = 0; i < plot.Slots; i++)
                {
                    if (!(values[i] > 0)) continue;
                    float h = Math.Max(1, (float)(Math.Min(values[i], top) / top * area.Height));
                    g.FillRectangle(b, X(i) + (w - bar * side) / 2 + bar * index, area.Bottom - h, gap > 0 ? bar : bar + 0.5f, h);
                }
            }
        }

        /// <summary>선. 기록이 없는 칸(절전·꺼짐)에서 끊는다.</summary>
        void Curve(Graphics g, ProcPlot.Line l, double top)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(l.Color, Math.Max(1.2f, S(1) * 1.3f)) { LineJoin = LineJoin.Round })
            {
                var run = new List<PointF>();
                for (int i = 0; i <= plot.Slots; i++)
                {
                    bool has = i < plot.Slots && !double.IsNaN(l.Values[i]);
                    if (has) run.Add(new PointF(X(i) + SlotWidth / 2, area.Bottom - (float)(Math.Min(l.Values[i], top) / top * area.Height)));
                    if (has || run.Count == 0) continue;
                    if (run.Count == 1) run.Add(new PointF(run[0].X + 1, run[0].Y));
                    g.DrawLines(p, run.ToArray());
                    run.Clear();
                }
            }
            g.SmoothingMode = old;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = !area.IsEmpty && e.X >= area.Left && e.X < area.Right && e.Y >= area.Top && e.Y <= area.Bottom ? Math.Min(plot.Slots - 1, (int)((e.X - area.Left) / SlotWidth)) : -1;
            if (i == hover) return;
            hover = i;
            string text = i >= 0 && plot.Tip != null ? plot.Tip(i) : null;
            if (text == null) tip.Hide(this); else tip.Show(text, this, e.X + S(12), e.Y + S(16));
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; tip.Hide(this); Invalidate(); }
    }
}

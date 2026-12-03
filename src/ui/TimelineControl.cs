using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 하루 활성 앱 타임라인 띠. 앱마다 고정 색, 선택한 앱 외에는 흐리게.
    /// 기본은 그날 기록이 있는 시간대만 보여 주고(정시 단위), 휠로 확대·축소, 막대를 끌어 고른 구간으로 확대.
    /// 확대하면 막대 아래 가로 스크롤바로 옮기고(Shift+휠도), Z로 한 단계 되돌리고, "전체 보기"·두 번 클릭으로 원래대로.
    /// 마우스를 올리면 앱·시각, 누르면 그 앱을 선택한다. 아래에 상위 앱 범례.
    /// </summary>
    class TimelineControl : Control
    {
        readonly TimelineViewState view = new TimelineViewState();
        List<RawSeg> segs = new List<RawSeg>();
        List<KeyValuePair<string, double>> topLegend = new List<KeyValuePair<string, double>>();
        Func<string, string> nameOf = k => k;
        readonly ToolTip tip = new ToolTip { InitialDelay = 0, ReshowDelay = 0, AutoPopDelay = 10000 };
        System.Drawing.Imaging.ImageAttributes fadedAttr;
        string lastTip;
        public Theme Theme = Theme.Light();
        public Func<string, Color> ColorOf = k => Color.Gray;
        /// <summary>앱 아이콘 (구간 안에 그린다). 없으면 색만.</summary>
        public Func<string, Image> IconOf;
        public string Selected;
        public event Action<string> SegmentClicked;
        public bool CanUndo { get { return view.CanUndo; } }
        public event Action UndoChanged;

        int PadX, BarTop, BarH, ScrollH, AxisH, LegendH;

        // 끌기: 막대 위에서는 구간 고르기(놓으면 그 구간으로 확대), 스크롤바 손잡이에서는 옮기기
        enum Drag { None, Select, Thumb }
        Drag drag; Point downAt; bool mouseDownOnBar, suppressClick; float selX1, selX2;
        DateTime thumbStartView, thumbRangeFrom, thumbRangeTo; float thumbDragWidth;
        RectangleF resetRect;   // "전체 보기" 단추 (확대했을 때만)
        bool thumbHot;          // 스크롤바 손잡이 위에 마우스가 있음
        bool hover;             // 조작 안내는 마우스를 올렸을 때만 (평소에는 범례 자리를 넓게)

        public TimelineControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Rescale();
        }

        void OnUndoChanged() { if (UndoChanged != null) UndoChanged(); }

        void DrawFaded(Graphics g, Image img, float x, float y, int size)
        {
            if (fadedAttr == null)
            {
                fadedAttr = new System.Drawing.Imaging.ImageAttributes();
                fadedAttr.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.3f });   // 고른 앱이 아니면 아이콘도 흐리게
            }
            g.DrawImage(img, new Rectangle((int)x, (int)y, size, size), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, fadedAttr);
        }

        void Rescale()
        {
            PadX = S(12); BarTop = S(6); BarH = S(34); ScrollH = S(12); AxisH = S(18); LegendH = S(20);
            Height = BarTop + BarH + ScrollH + AxisH + LegendH + S(6);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Rescale(); }

        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Rescale(); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tip.Dispose();
                if (fadedAttr != null) { fadedAttr.Dispose(); fadedAttr = null; }
            }
            base.Dispose(disposing);
        }

        int S(int v) { return UiScale.Px(this, v); }

        public void SetData(DateTime day, List<RawSeg> active, Func<string, string> nameOf)
        {
            segs = active;
            this.nameOf = nameOf;
            var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in segs) { double v; totals.TryGetValue(s.AppId, out v); totals[s.AppId] = v + s.Seconds; }
            topLegend = new List<KeyValuePair<string, double>>(totals);
            topLegend.Sort((a, b) => b.Value.CompareTo(a.Value));
            if (view.SetData(day, segs)) OnUndoChanged();
            Invalidate();
        }

        /// <summary>한 단계 되돌리기 (Z). 되돌릴 것이 없으면 false.</summary>
        public bool Undo()
        {
            if (!view.Undo()) return false;
            OnUndoChanged();
            Invalidate();
            return true;
        }

        /// <summary>전체 보기 (기본 범위). 되돌릴 수 있게 지금 범위를 쌓는다.</summary>
        public void ResetView()
        {
            if (!view.ResetView()) return;
            OnUndoChanged();
            Invalidate();
        }

        /// <summary>바깥(시간대별 그래프)에서 범위를 정해 확대. Z로 되돌릴 수 있다.</summary>
        public void ShowRange(DateTime from, DateTime to)
        {
            if (!view.ZoomTo(from, to)) return;
            OnUndoChanged();
            Invalidate();
        }

        float BarLeft { get { return PadX; } }
        float Span { get { return Math.Max(1, Width - PadX * 2); } }

        float X(DateTime t)
        {
            double frac = (t - view.ViewStart).TotalSeconds / (view.ViewEnd - view.ViewStart).TotalSeconds;
            return BarLeft + (float)(frac * Span);
        }

        DateTime TimeAt(float x)
        {
            double frac = (x - BarLeft) / Span;
            return view.ViewStart.AddSeconds(frac * (view.ViewEnd - view.ViewStart).TotalSeconds);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new RectangleF(PadX, BarTop, Span, BarH);
            using (var b = new SolidBrush(Theme.Track)) FillRounded(g, b, track, S(4));

            int axisTop = BarTop + BarH + ScrollH;
            PaintAxis(g, axisTop);
            PaintScrollBar(g);
            PaintSegments(g, track);
            PaintLegend(g, axisTop + AxisH + S(2));
        }

        void PaintAxis(Graphics g, int axisTop)
        {
            int[] steps = { 5, 10, 15, 30, 60, 120, 180, 360 };
            double spanMin = (view.ViewEnd - view.ViewStart).TotalMinutes;
            int step = 360;
            foreach (int st in steps) if (Span * st / spanMin >= S(44)) { step = st; break; }
            using (var pen = new Pen(Theme.Grid))
            using (var tb = new SolidBrush(Theme.Subtle))
            {
                var t0 = view.Day.AddMinutes(Math.Ceiling((view.ViewStart - view.Day).TotalMinutes / step) * step);
                for (var t = t0; t <= view.ViewEnd; t = t.AddMinutes(step))
                {
                    float x = X(t);
                    g.DrawLine(pen, x, axisTop - S(2), x, axisTop + S(1));
                    int h = (int)(t - view.Day).TotalHours;
                    string s = step >= 60 ? h.ToString("00") : h.ToString("00") + ":" + t.Minute.ToString("00");
                    var sz = g.MeasureString(s, Font);
                    g.DrawString(s, Font, tb, Math.Max(0, Math.Min(Width - sz.Width, x - sz.Width / 2)), axisTop);
                }
            }
        }

        void PaintScrollBar(Graphics g)
        {
            RectangleF thumb;
            if (!ScrollGeometry(out thumb)) return;
            var bar = ScrollTrack;
            using (var b = new SolidBrush(Theme.Track)) FillRounded(g, b, bar, bar.Height / 2);
            Color tc = drag == Drag.Thumb ? Theme.Text : thumbHot ? Theme.Subtle : Themer.Mix(Theme.Track, Theme.Subtle, 0.6);
            using (var b = new SolidBrush(tc)) FillRounded(g, b, thumb, thumb.Height / 2);
        }

        void PaintSegments(Graphics g, RectangleF track)
        {
            g.SmoothingMode = SmoothingMode.None;
            var state = g.Save();
            g.SetClip(track);
            int ico = S(16);
            using (var segBrush = new SolidBrush(Theme.Accent))
                foreach (var s in segs)
                {
                    if (s.End <= view.ViewStart || s.Start >= view.ViewEnd) continue;
                    float x1 = X(s.Start), x2 = Math.Max(X(s.End), x1 + 1);
                    float vx1 = Math.Max(x1, track.Left), vx2 = Math.Min(x2, track.Right);
                    if (vx2 <= vx1) continue;
                    var c = ColorOf(s.AppId);
                    bool faded = Selected != null && !string.Equals(Selected, s.AppId, StringComparison.OrdinalIgnoreCase);
                    if (faded) c = Color.FromArgb(55, c);
                    segBrush.Color = c;
                    g.FillRectangle(segBrush, vx1, BarTop + S(2), Math.Max(1, vx2 - vx1), BarH - S(4));
                    var img = IconOf == null ? null : IconOf(s.AppId);
                    if (img != null && vx2 - vx1 >= ico + S(8))
                    {
                        float ix = (vx1 + vx2 - ico) / 2, iy = BarTop + (BarH - ico) / 2f;
                        if (faded) DrawFaded(g, img, ix, iy, ico);
                        else g.DrawImage(img, ix, iy, ico, ico);
                    }
                }
            if (drag == Drag.Select)
            {
                float a = Math.Max(track.Left, Math.Min(selX1, selX2)), b2 = Math.Min(track.Right, Math.Max(selX1, selX2));
                using (var b = new SolidBrush(Color.FromArgb(70, Theme.Accent))) g.FillRectangle(b, a, track.Top, b2 - a, track.Height);
                using (var p = new Pen(Theme.Accent)) g.DrawRectangle(p, a, track.Top, b2 - a, track.Height - 1);
            }
            g.Restore(state);
        }

        void PaintLegend(Graphics g, float ly)
        {
            float lx = PadX;
            resetRect = RectangleF.Empty;
            using (var tb = new SolidBrush(Theme.Subtle))
            {
                bool zoomed = view.UserZoomed && topLegend.Count > 0;
                string hint = topLegend.Count == 0 || !(hover || zoomed) ? ""
                    : zoomed ? "Z: 되돌리기" : "휠: 확대 · 끌기: 구간 확대 · 아래 시간대 막대를 누르면 그 1시간으로";
                float hintW = hint.Length == 0 ? 0 : g.MeasureString(hint, Font).Width + S(12);
                if (zoomed)
                {
                    const string resetText = "전체 보기";
                    var rs = g.MeasureString(resetText, Font);
                    resetRect = new RectangleF(Width - PadX - rs.Width - S(12), ly - S(2), rs.Width + S(12), rs.Height + S(4));
                    using (var b = new SolidBrush(Theme.Track)) FillRounded(g, b, resetRect, S(4));
                    using (var b = new SolidBrush(Theme.Text)) g.DrawString(resetText, Font, b, resetRect.X + S(6), resetRect.Y + S(2));
                    hintW += resetRect.Width + S(8);
                }
                for (int i = 0; i < topLegend.Count; i++)
                {
                    string label = nameOf(topLegend[i].Key);
                    var sz = g.MeasureString(label, Font);
                    if (lx + S(14) + sz.Width > Width - PadX - hintW) break;
                    using (var b = new SolidBrush(ColorOf(topLegend[i].Key))) g.FillRectangle(b, lx, ly + S(4), S(10), S(10));
                    g.DrawString(label, Font, tb, lx + S(13), ly + S(1));
                    lx += S(13) + sz.Width + S(12);
                }
                if (hint.Length > 0) g.DrawString(hint, Font, tb, Math.Max(PadX, Width - PadX - hintW + S(12)), ly + S(1));
                if (topLegend.Count == 0) g.DrawString("이 날은 기록이 없습니다", Font, tb, PadX, ly + S(1));
            }
        }

        RawSeg Hit(Point p)
        {
            if (p.Y < BarTop - 4 || p.Y > BarTop + BarH + 4) return null;
            RawSeg best = null;
            foreach (var s in segs)
            {
                if (s.End <= view.ViewStart || s.Start >= view.ViewEnd) continue;
                float x1 = X(s.Start) - 2, x2 = Math.Max(X(s.End), x1 + 3) + 2;   // 얇은 구간도 잡히게 여유
                if (p.X >= x1 && p.X <= x2) { best = s; if (p.X >= x1 + 2 && p.X <= x2 - 2) break; }
            }
            return best;
        }

        RectangleF ScrollTrack { get { return new RectangleF(PadX, BarTop + BarH + S(4), Span, S(6)); } }

        /// <summary>스크롤바 손잡이 위치. 옮길 곳이 없으면(기본 보기) false.</summary>
        bool ScrollGeometry(out RectangleF thumb)
        {
            thumb = RectangleF.Empty;
            if (!view.UserZoomed) return false;
            DateTime a, b;
            if (drag == Drag.Thumb) { a = thumbRangeFrom; b = thumbRangeTo; }
            else view.ScrollRange(out a, out b);
            double total = (b - a).TotalSeconds;
            double spanSec = (view.ViewEnd - view.ViewStart).TotalSeconds;
            if (spanSec >= total - 1) return false;
            var t = ScrollTrack;
            float w = Math.Max(S(24), (float)(spanSec / total * t.Width));
            double room = total - spanSec;
            float x = t.Left + (room <= 0 ? 0 : (float)((view.ViewStart - a).TotalSeconds / room * (t.Width - w)));
            thumb = new RectangleF(x, t.Top, w, t.Height);
            return true;
        }

        bool OnScrollBar(Point p)
        {
            var t = ScrollTrack;
            return p.Y >= t.Top - S(4) && p.Y <= t.Bottom + S(4) && p.X >= t.Left && p.X <= t.Right;
        }

        bool OnBar(Point p) { return p.Y >= BarTop - 4 && p.Y <= BarTop + BarH + 2 && p.X >= PadX && p.X <= PadX + Span; }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Shift) != 0)
            {
                if (!view.CanScroll) return;
                DateTime a, b; view.ScrollRange(out a, out b);
                double step = (view.ViewEnd - view.ViewStart).TotalSeconds * 0.15 * (e.Delta > 0 ? -1 : 1);
                view.PanTo(view.ViewStart.AddSeconds(step), a, b);
            }
            else
            {
                if (view.ZoomAround(TimeAt(e.X), e.Delta > 0 ? 0.7 : 1 / 0.7)) OnUndoChanged();
            }
            lastTip = null; tip.Hide(this);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();   // 휠 입력을 받도록
            if (e.Button != MouseButtons.Left) return;
            downAt = e.Location; drag = Drag.None; mouseDownOnBar = false; suppressClick = false;
            if (!resetRect.IsEmpty && resetRect.Contains(e.Location)) { ResetView(); suppressClick = true; return; }
            RectangleF thumb;
            if (ScrollGeometry(out thumb) && OnScrollBar(e.Location))
            {
                suppressClick = true;
                if (e.X >= thumb.Left && e.X <= thumb.Right)
                {
                    // 끌기 시작 시점의 전체 범위를 고정해, 이동 도중 ScrollRange가 수축하며 손잡이가 튀는 현상을 막는다
                    view.ScrollRange(out thumbRangeFrom, out thumbRangeTo);
                    thumbStartView = view.ViewStart;
                    thumbDragWidth = thumb.Width;
                    drag = Drag.Thumb;
                    Invalidate();
                    return;
                }
                DateTime a, b; view.ScrollRange(out a, out b);
                var t = ScrollTrack;
                var at = a.AddSeconds((e.X - t.Left) / t.Width * (b - a).TotalSeconds);
                view.PanTo(at.AddSeconds(-(view.ViewEnd - view.ViewStart).TotalSeconds / 2), a, b);
                Invalidate();
                return;
            }
            mouseDownOnBar = OnBar(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (drag == Drag.Select)
            {
                float x1 = Math.Max(PadX, Math.Min(selX1, selX2)), x2 = Math.Min(PadX + Span, Math.Max(selX1, selX2));
                if (x2 - x1 >= 3 && view.ZoomTo(TimeAt(x1), TimeAt(x2))) OnUndoChanged();
                suppressClick = true;
            }
            else if (drag == Drag.Thumb) suppressClick = true;
            drag = Drag.None;
            mouseDownOnBar = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (drag != Drag.None || mouseDownOnBar)
            {
                drag = Drag.None;
                mouseDownOnBar = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && drag == Drag.Thumb)
            {
                double room = (thumbRangeTo - thumbRangeFrom).TotalSeconds - (view.ViewEnd - view.ViewStart).TotalSeconds;
                double secPerPx = room / Math.Max(1, ScrollTrack.Width - thumbDragWidth);
                view.PanTo(thumbStartView.AddSeconds((e.X - downAt.X) * secPerPx), thumbRangeFrom, thumbRangeTo);
                Invalidate();
                return;
            }
            if (e.Button == MouseButtons.Left && (drag == Drag.Select || (drag == Drag.None && mouseDownOnBar && Math.Abs(e.X - downAt.X) > 4)))
            {
                if (drag != Drag.Select) { drag = Drag.Select; selX1 = downAt.X; }
                selX2 = e.X;
                Cursor = Cursors.IBeam;
                lastTip = null; tip.Hide(this);
                Invalidate();
                return;
            }
            RectangleF th;
            bool hot = ScrollGeometry(out th) && OnScrollBar(e.Location) && e.X >= th.Left && e.X <= th.Right;
            if (hot != thumbHot) { thumbHot = hot; Invalidate(); }
            if (!resetRect.IsEmpty && resetRect.Contains(e.Location)) { Cursor = Cursors.Hand; tip.Hide(this); lastTip = null; return; }
            var s = Hit(e.Location);
            string text = s == null ? null
                : nameOf(s.AppId) + "\n" + Fmt.Clock(s.Start) + "–" + Fmt.Clock(s.End) + " (" + Fmt.Long(s.Seconds) + ")";
            if (text != lastTip)
            {
                lastTip = text;
                if (text == null) tip.Hide(this); else tip.Show(text, this, e.X + 12, e.Y + 16);
            }
            Cursor = s == null ? Cursors.Default : Cursors.Hand;
        }

        protected override void OnMouseLeave(EventArgs e) { lastTip = null; tip.Hide(this); hover = false; thumbHot = false; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (suppressClick || drag != Drag.None) { suppressClick = false; return; }
            var s = Hit(e.Location);
            if (s != null && SegmentClicked != null) SegmentClicked(s.AppId);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && OnBar(e.Location)) ResetView();
        }

        public static void FillRounded(Graphics g, Brush b, RectangleF r, float radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2f);
            if (radius < 0.5f) { g.FillRectangle(b, r); return; }
            using (var path = new GraphicsPath())
            {
                float d = radius * 2;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }
    }
}

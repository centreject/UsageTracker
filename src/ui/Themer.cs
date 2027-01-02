using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>컨트롤 트리에 라이트·다크 색을 입힌다. 제목 표시줄과 스크롤바도 다크로 바꾼다.</summary>
    static class Themer
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        sealed class ThemeSlot { public Theme Value; public bool Hooked; }
        static readonly ConditionalWeakTable<Control, ThemeSlot> nativeThemes = new ConditionalWeakTable<Control, ThemeSlot>();

        public static void TitleBar(Form f, Theme t)
        {
            int v = t.Dark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(f.Handle, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref v, 4) != 0)
                    DwmSetWindowAttribute(f.Handle, 19, ref v, 4);   // 이전 Windows 10 빌드
            }
            catch { }
        }

        public static void Apply(Control c, Theme t)
        {
            if (c is Form || c is Panel || c is SplitterPanel || c is TableLayoutPanel || c is FlowLayoutPanel || c is UserControl)
            {
                c.BackColor = c.Tag as string == "panel" ? t.Panel : c.Tag as string == "warn" ? WarnBack(t) : t.Back;
                c.ForeColor = t.Text;
                if (c is DetailPanel) ((DetailPanel)c).Theme = t;
                if (c is ProcessView) ((ProcessView)c).Theme = t;
                // 스크롤되는 패널(상세 패널 등)의 스크롤바도 테마에 맞춘다 (다크에서 흰 스크롤바가 튀지 않게)
                if (!(c is Form) && ((ScrollableControl)c).AutoScroll) DarkScrollBars(c, t);
            }
            else if (c is SplitContainer)
            {
                c.BackColor = t.Border;   // 가르는 선
            }
            else if (c is LinkLabel)
            {
                var l = (LinkLabel)c;
                var lc = c.Tag as string == "danger" ? Danger(t) : t.Accent;
                l.LinkColor = lc; l.ActiveLinkColor = lc; l.VisitedLinkColor = lc;
            }
            else if (c is Label)
            {
                c.ForeColor = c.Tag as string == "subtle" ? t.Subtle : c.Tag as string == "danger" ? Danger(t) : c.Tag as string == "warn" ? WarnText(t) : t.Text;
            }
            else if (c is ViewTab) { c.BackColor = t.Back; ((ViewTab)c).Theme = t; }
            else if (c is RadioButton && ((RadioButton)c).Appearance == Appearance.Button)
            {
                var r = (RadioButton)c;
                r.FlatAppearance.BorderColor = t.Border;
                r.FlatAppearance.CheckedBackColor = t.Accent;
                r.FlatAppearance.MouseOverBackColor = r.Checked ? t.Accent : t.Track;
                r.BackColor = t.Back;
                r.ForeColor = r.Checked ? Color.White : t.Text;
            }
            else if (c is ButtonBase)
            {
                var b = (ButtonBase)c;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = t.Border;
                b.FlatAppearance.MouseOverBackColor = t.Track;
                b.BackColor = t.Back;
                b.ForeColor = c.Tag as string == "danger" ? Danger(t) : (c.Tag as string == "subtle" ? t.Subtle : t.Text);
                if (c is FlatButton) ((FlatButton)c).Theme = t;
                if (c is ThemedCheckBox) ((ThemedCheckBox)c).Theme = t;
            }
            else if (c is TextBox || c is NumericUpDown)
            {
                c.BackColor = t.Dark ? t.Panel : Color.White;
                c.ForeColor = t.Text;
                if (c is TextBox && ((TextBox)c).Multiline) DarkScrollBars(c, t);   // 업데이트 창의 변경 내용 등
            }
            else if (c is ThemedComboBox)
            {
                c.BackColor = t.Dark ? t.Panel : Color.White;
                c.ForeColor = t.Text;
                ((ThemedComboBox)c).Theme = t;
            }
            else if (c is ListBox)
            {
                c.BackColor = t.Dark ? t.Panel : Color.White;
                c.ForeColor = t.Text;
                DarkScrollBars(c, t);   // 설정 창의 기록 제외 목록
            }
            else if (c is ListView)
            {
                c.BackColor = t.Back;
                c.ForeColor = t.Text;
                ApplyNativeTheme(c, t, true);
            }
            else if (c is TimelineControl) { ((TimelineControl)c).Theme = t; c.Invalidate(); }
            else if (c is HourlyChart) { ((HourlyChart)c).Theme = t; c.Invalidate(); }
            else if (c is ProcChart) ((ProcChart)c).Theme = t;

            if (c.ContextMenuStrip != null) Menu(c.ContextMenuStrip, t);
            foreach (Control child in c.Controls) Apply(child, t);
        }

        /// <summary>목록과 그 머리글을 테마에 맞춘다. 머리글은 마지막 열 오른쪽 빈자리를 Windows가 그리므로,
        /// 머리글에도 다크 테마를 입혀야 다크에서 흰 세로 막대가 생기지 않는다.
        /// 목록 자체는 DarkMode_Explorer: ItemsView 테마는 스크롤바를 밝게 그린다 (칸은 직접 그리므로 항목 모양은 그대로)</summary>
        static void ThemeListView(IntPtr h, Theme t)
        {
            SetWindowTheme(h, t.Dark ? "DarkMode_Explorer" : "Explorer", null);
            IntPtr header = Native.SendMessage(h, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) SetWindowTheme(header, t.Dark ? "DarkMode_ItemsView" : "ItemsView", null);
        }

        static void DarkScrollBars(Control c, Theme t) { ApplyNativeTheme(c, t, false); }

        /// <summary>핸들이 아직 없거나 나중에 다시 만들어져도 항상 최신 테마가 적용되게 1회만 이벤트를 건다.</summary>
        static void ApplyNativeTheme(Control c, Theme t, bool isListView)
        {
            var slot = nativeThemes.GetOrCreateValue(c);
            slot.Value = t;
            if (!slot.Hooked)
            {
                slot.Hooked = true;
                c.HandleCreated += (s, e) =>
                {
                    var ctrl = (Control)s;
                    ThemeSlot cur;
                    if (!nativeThemes.TryGetValue(ctrl, out cur) || cur.Value == null) return;
                    if (isListView) ThemeListView(ctrl.Handle, cur.Value);
                    else SetWindowTheme(ctrl.Handle, cur.Value.Dark ? "DarkMode_Explorer" : "Explorer", null);
                };
            }
            if (c.IsHandleCreated)
            {
                if (isListView) ThemeListView(c.Handle, t);
                else SetWindowTheme(c.Handle, t.Dark ? "DarkMode_Explorer" : "Explorer", null);
            }
        }

        /// <summary>두 색을 섞는다. k=0이면 a, 1이면 b.</summary>
        public static Color Mix(Color a, Color b, double k)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
        }

        public static Color Danger(Theme t) { return t.Dark ? Color.FromArgb(0xe6, 0x67, 0x67) : Color.FromArgb(0xd0, 0x3b, 0x3b); }

        /// <summary>경고 띠(기록 프로그램 꺼짐) 배경·글씨.</summary>
        public static Color WarnBack(Theme t) { return t.Dark ? Color.FromArgb(0x4a, 0x3b, 0x10) : Color.FromArgb(0xff, 0xf1, 0xc2); }
        public static Color WarnText(Theme t) { return t.Dark ? Color.FromArgb(0xf5, 0xd7, 0x7a) : Color.FromArgb(0x6b, 0x52, 0x00); }

        /// <summary>테마 색 고르기 상자 (목록에서 하나 고르는 것만). 평면 콤보 상자는 다크 테마에서도 테두리와 단추가 흰색이라, 다 그린 뒤 덮어 그린다.</summary>
        public sealed class ThemedComboBox : ComboBox
        {
            Theme theme;
            public Theme Theme { get { return theme; } set { theme = value; Invalidate(); } }

            public ThemedComboBox() { DropDownStyle = ComboBoxStyle.DropDownList; FlatStyle = FlatStyle.Flat; }

            // Windows는 고른 것이나 포커스가 바뀌면 WM_PAINT 없이 바로 그린다: 다시 덮어 그리게 한다
            protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
            protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }

            protected override void WndProc(ref Message m)
            {
                IntPtr given = m.WParam;      // WinForms가 그리면서 m.WParam에 제가 연 DC를 넣고, 닫은 뒤에도 그대로 둔다
                base.WndProc(ref m);
                if (m.Msg != 0x000F /*WM_PAINT*/ || theme == null) return;
                using (var g = given == IntPtr.Zero ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(given)) Draw(g);
            }

            void Draw(Graphics g)
            {
                int button = UiScale.Px(this, 20), a = UiScale.Px(this, 4), x = Width - button / 2 - 1, y = Height / 2;
                using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
                using (var p = new Pen(theme.Subtle)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                using (var b = new SolidBrush(ForeColor)) g.FillPolygon(b, new[] { new Point(x - a, y - a / 2), new Point(x + a + 1, y - a / 2), new Point(x, y - a / 2 + a + 1) });
                var text = new Rectangle(UiScale.Px(this, 3), 1, Width - button - UiScale.Px(this, 3), Height - 2);
                TextRenderer.DrawText(g, Text, Font, text, ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, new Rectangle(3, 3, Width - button - 3, Height - 6));
            }
        }

        /// <summary>
        /// 테마 색 체크 상자. 기본 평면 체크 상자는 다크 테마에서 회색으로 채운 사각형이라 켜짐·꺼짐을 구분하기 어렵다:
        /// 꺼짐은 테두리만, 켜짐은 강조색으로 채우고 흰 체크 표시.
        /// </summary>
        public sealed class ThemedCheckBox : CheckBox
        {
            Theme theme;
            public Theme Theme { get { return theme; } set { theme = value; Invalidate(); } }

            protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
            protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

            public override Size GetPreferredSize(Size proposedSize)
            {
                double k = DeviceDpi / 96.0;
                int box = (int)Math.Round(14 * k), gap = (int)Math.Round(6 * k);
                var text = TextRenderer.MeasureText(Text ?? "", Font, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                return new Size(box + gap + text.Width + (int)Math.Round(4 * k), Math.Max(box + 2, text.Height + 2));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (theme == null) { base.OnPaint(e); return; }
                var g = e.Graphics;
                g.Clear(Parent != null ? Parent.BackColor : BackColor);
                double k = DeviceDpi / 96.0;
                int box = (int)Math.Round(14 * k), gap = (int)Math.Round(6 * k);
                var r = new Rectangle(0, (Height - box) / 2, box - 1, box - 1);
                Color accent = Enabled ? theme.Accent : Mix(theme.Back, theme.Accent, 0.45);
                Color line = Enabled ? theme.Subtle : Mix(theme.Back, theme.Subtle, 0.5);
                using (var fill = new SolidBrush(Checked ? accent : (theme.Dark ? theme.Back : Color.White))) g.FillRectangle(fill, r);
                using (var pen = new Pen(Checked ? accent : line)) g.DrawRectangle(pen, r);
                if (Checked)
                {
                    var old = g.SmoothingMode;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var pen = new Pen(Color.White, (float)(1.8 * k)))
                        g.DrawLines(pen, new[] {
                            new PointF(r.X + box * 0.22f, r.Y + box * 0.52f),
                            new PointF(r.X + box * 0.42f, r.Y + box * 0.72f),
                            new PointF(r.X + box * 0.78f, r.Y + box * 0.30f) });
                    g.SmoothingMode = old;
                }
                var tr = new Rectangle(box + gap, 0, Width - box - gap, Height);
                TextRenderer.DrawText(g, Text, Font, tr, Enabled ? ForeColor : Mix(theme.Back, theme.Text, 0.42),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, tr);
            }
        }

        /// <summary>창 맨 위에서 화면을 바꾸는 탭. 고른 탭은 굵은 글씨와 강조색 밑줄.</summary>
        public sealed class ViewTab : RadioButton
        {
            Theme theme = Theme.Light();
            bool over;
            Font bold, boldBase;
            public Theme Theme { get { return theme; } set { theme = value; Invalidate(); } }

            public ViewTab() { Appearance = Appearance.Button; FlatStyle = FlatStyle.Flat; Cursor = Cursors.Hand; }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; Invalidate(); }
            protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
            protected override void Dispose(bool disposing) { if (disposing && bold != null) { bold.Dispose(); bold = null; } base.Dispose(disposing); }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (bold == null || boldBase != Font) { if (bold != null) bold.Dispose(); boldBase = Font; bold = new Font(Font, FontStyle.Bold); }
                e.Graphics.Clear(theme.Back);
                int line = UiScale.Px(this, 3);
                var r = new Rectangle(0, 0, Width, Height - line);
                TextRenderer.DrawText(e.Graphics, Text, Checked ? bold : Font, r, Checked || over ? theme.Text : theme.Subtle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (Checked || over) using (var b = new SolidBrush(Checked ? theme.Accent : theme.Border)) e.Graphics.FillRectangle(b, 0, Height - line, Width, line);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, r);
            }
        }

        public static void Menu(ToolStrip m, Theme t)
        {
            m.Renderer = new ToolStripProfessionalRenderer(new MenuColors(t));
            m.BackColor = t.Panel;
            m.ForeColor = t.Text;
            foreach (ToolStripItem i in m.Items) i.ForeColor = i.Tag as string == "danger" ? Danger(t) : t.Text;
        }

        /// <summary>WinForms는 비활성 단추 글씨를 음각(흰 그림자 + 회색)으로 그려 다크 테마에서 번져 보인다.
        /// 비활성일 때만 테마의 흐린 글씨색으로 선명하게 직접 그린다.</summary>
        public sealed class FlatButton : Button
        {
            Theme theme;
            public Theme Theme { get { return theme; } set { theme = value; Invalidate(); } }

            protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled || theme == null) { base.OnPaint(e); return; }
                var g = e.Graphics;
                g.Clear(BackColor);
                using (var pen = new Pen(Mix(theme.Back, theme.Border, 0.6)))
                    g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Mix(theme.Back, theme.Text, 0.42),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        sealed class MenuColors : ProfessionalColorTable
        {
            readonly Theme t;
            public MenuColors(Theme t) { this.t = t; UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return t.Panel; } }
            public override Color ImageMarginGradientBegin { get { return t.Panel; } }
            public override Color ImageMarginGradientMiddle { get { return t.Panel; } }
            public override Color ImageMarginGradientEnd { get { return t.Panel; } }
            public override Color MenuBorder { get { return t.Border; } }
            public override Color MenuItemBorder { get { return t.Track; } }
            public override Color MenuItemSelected { get { return t.Track; } }
            public override Color SeparatorDark { get { return t.Border; } }
            public override Color SeparatorLight { get { return t.Panel; } }
        }
    }
}

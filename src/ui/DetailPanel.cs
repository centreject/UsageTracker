using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>오른쪽 상세 패널. 사용 시간 탭과 프로세스 탭이 함께 쓴다. Fill 안에서 Add*로 줄을 채운다.</summary>
    sealed class DetailPanel : TableLayoutPanel
    {
        public Theme Theme = Theme.Light();
        public Font TitleFont, HeaderFont;

        readonly ToolTip tip = new ToolTip { AutoPopDelay = 15000 };
        string lastKey;
        List<Control[]> rows = new List<Control[]>();   // 지금 보이는 줄 (왼쪽, 오른쪽. 오른쪽이 null이면 두 칸을 걸친 줄)
        List<Control[]> newRows;                        // 만드는 중인 줄

        public DetailPanel()
        {
            Dock = DockStyle.Fill;
            ColumnCount = 2;
            Padding = new Padding(16, 14, 12, 12);
            AutoScroll = true;
            Tag = "panel";
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) tip.Dispose();
        }

        int ScalePx(int px) { return UiScale.Px(this, px); }

        /// <summary>
        /// 패널을 다시 채운다. 줄을 새로 만든 뒤, 앞에서부터 모양이 같은 줄은 있던 컨트롤에 내용만 옮기고 나머지만 바꾼다:
        /// 앱을 고를 때마다 컨트롤 20여 개의 창을 없애고 새로 만드느라 느렸다.
        /// key가 지난번과 같으면 스크롤 자리를 지킨다.
        /// </summary>
        public void Fill(string key, Action build)
        {
            newRows = new List<Control[]>();
            build();

            bool sameKey = string.Equals(key, lastKey, StringComparison.OrdinalIgnoreCase);
            lastKey = key;
            int keep = 0;
            while (keep < newRows.Count && keep < rows.Count && SameShape(rows[keep], newRows[keep])) keep++;
            if (keep == newRows.Count && keep == rows.Count) PutRows(keep, sameKey);
            else Redraw.Run(this, () => PutRows(keep, sameKey));   // 줄이 늘거나 주는 동안은 그리지 않고 한 번에
        }

        void PutRows(int keep, bool sameKey)
        {
            int savedY = sameKey ? -AutoScrollPosition.Y : 0;
            // 줄이 크게 줄면 표가 남는 높이를 마지막 줄에 주어 스크롤 범위가 줄지 않는다: 껐다 켜서 처음부터 다시 정하게 한다
            bool shorter = newRows.Count < rows.Count;
            SuspendLayout();
            AutoScrollPosition = Point.Empty;
            if (shorter) AutoScroll = false;
            for (int i = 0; i < keep; i++)
            {
                for (int c = 0; c < 2; c++)
                    if (newRows[i][c] != null) { CopyContent(newRows[i][c], rows[i][c]); newRows[i][c].Dispose(); }
                newRows[i] = rows[i];
            }
            for (int i = keep; i < rows.Count; i++)
                foreach (var c in rows[i]) if (c != null) { tip.SetToolTip(c, null); c.Dispose(); }
            while (RowStyles.Count > keep) RowStyles.RemoveAt(RowStyles.Count - 1);
            RowCount = newRows.Count + 1;
            for (int i = keep; i < newRows.Count; i++)
            {
                RowStyles.Add(new RowStyle(SizeType.AutoSize));
                Control left = newRows[i][0], right = newRows[i][1];
                Controls.Add(left, 0, i);
                if (right != null) { Controls.Add(right, 1, i); tip.SetToolTip(right, right.AccessibleDescription); }
                else SetColumnSpan(left, 2);
            }
            // 표의 스크롤 범위에는 위아래 여백이 들어가지 않아 맨 아래 줄이 잘렸다: 그만큼의 빈 줄을 끝에 둔다
            RowStyles.Add(new RowStyle(SizeType.Absolute, Padding.Vertical));
            rows = newRows;
            ResumeLayout(true);
            if (shorter) AutoScroll = true;      // 스크롤 없이 한 번 배치한 뒤에
            // 스크롤 범위는 배치하기 전의 높이로 정해지고, 막대가 생기거나 없어지면 폭이 바뀌어 높이도 달라진다. 그대로일 때까지 되풀이한다:
            // 그러지 않으면 아래쪽이 끝까지 스크롤되지 않거나 필요 없는 스크롤 막대가 남는다
            Size range = Size.Empty;
            for (int i = 0; i < 4 && range != DisplayRectangle.Size; i++) { range = DisplayRectangle.Size; PerformLayout(); }
            if (savedY > 0) AutoScrollPosition = new Point(0, savedY);
        }

        static bool SameShape(Control[] a, Control[] b)
        {
            return SameShape(a[0], b[0]) && (a[1] == null) == (b[1] == null) && (a[1] == null || SameShape(a[1], b[1]));
        }

        static bool SameShape(Control a, Control b)
        {
            if (a.GetType() != b.GetType() || a.Controls.Count != b.Controls.Count) return false;
            for (int i = 0; i < a.Controls.Count; i++) if (!SameShape(a.Controls[i], b.Controls[i])) return false;
            return true;
        }

        /// <summary>내용과 모양을 옮긴다. 눌렀을 때 할 일은 Tag에 있어 함께 옮겨진다 (OnPick).</summary>
        void CopyContent(Control from, Control to)
        {
            to.Text = from.Text;
            // 따로 정한 글꼴(제목·소제목)만 옮기고 나머지는 창 글꼴을 물려받게 둔다: 배율이 다른 모니터로 옮기면 창 글꼴이 바뀐다
            if (to is Label) to.Font = from.Font.Equals(DefaultFont) ? null : from.Font;
            to.ForeColor = from.ForeColor;
            to.ResetBackColor();   // 창을 연 채 테마를 바꾸면 Themer가 칸마다 바탕색을 칠해 둔다
            to.Margin = from.Margin;
            to.MaximumSize = from.MaximumSize;
            to.Cursor = from.Cursor;
            to.Tag = from.Tag;
            if (to.AccessibleDescription != from.AccessibleDescription)
            {
                to.AccessibleDescription = from.AccessibleDescription;
                tip.SetToolTip(to, from.AccessibleDescription);
            }
            var picture = to as PictureBox;
            if (picture != null)
            {
                picture.Image = ((PictureBox)from).Image;
                picture.Size = from.Size;
                picture.Visible = picture.Image != null;
            }
            for (int i = 0; i < from.Controls.Count; i++) CopyContent(from.Controls[i], to.Controls[i]);
        }

        static void OnPick(object sender, EventArgs e)
        {
            var action = ((Control)sender).Tag as Action;
            if (action != null) action();
        }

        public void AddRow(Control left, Control right) { newRows.Add(new[] { left, right }); }

        /// <summary>글자 하나. 앱 이름의 &를 단축키 표시로 읽어 지우지 않게 한다.</summary>
        static Label NewLabel(string text, Color color, Padding margin, int maxWidth = 0)
        {
            return new Label { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = color, Margin = margin, MaximumSize = new Size(maxWidth, 0) };
        }

        public void AddTitle(Image icon, string text)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            int icoSz = ScalePx(24);
            // 아이콘이 없어도 자리는 만들어 둔다: 요약과 앱 상세의 제목 줄이 같은 모양이어야 다시 쓴다
            panel.Controls.Add(new PictureBox { Image = icon, Visible = icon != null, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(icoSz, icoSz), Margin = new Padding(0, 4, 8, 0) });
            var title = NewLabel(text, Theme.Text, new Padding(3, 0, 3, 0), ScalePx(260));
            title.Font = TitleFont;
            panel.Controls.Add(title);
            AddRow(panel, null);
        }

        /// <summary>아이콘 + 이름 | 값. 누르면 pick.</summary>
        public void AddPick(Image icon, string name, string value, Action pick)
        {
            int ico = ScalePx(16);
            var left = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 12, 2) };
            left.Controls.Add(new PictureBox { Image = icon, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(ico, ico), Margin = new Padding(0, 1, 6, 0) });
            left.Controls.Add(NewLabel(name, Theme.Text, new Padding(0, 1, 0, 0), ScalePx(150)));
            // 값도 같은 줄에 넣고 두 칸을 걸쳐 놓는다 (긴 앱 이름이 왼쪽 칸을 넓혀 다른 줄의 값이 접히지 않게)
            left.Controls.Add(NewLabel(value, Theme.Subtle, new Padding(8, 1, 0, 0)));
            foreach (var c in new Control[] { left, left.Controls[0], left.Controls[1], left.Controls[2] }) { c.Cursor = Cursors.Hand; c.Tag = pick; c.Click += OnPick; }
            AddRow(left, null);
        }

        /// <summary>탐색기에서 그 파일을 고른 채 여는 링크.</summary>
        public void AddFileLink(string path)
        {
            var link = new LinkLabel { Text = "파일 위치 열기", AutoSize = true, Margin = new Padding(0, 2, 0, 8), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent, VisitedLinkColor = Theme.Accent };
            link.Tag = (Action)(() => { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } });
            link.LinkClicked += OnPick;
            AddRow(new Label(), link);
        }

        public Label AddField(string name, string value)
        {
            var v = NewLabel(value, Theme.Text, new Padding(0, 3, 0, 3), ScalePx(200));
            AddRow(NewLabel(name, Theme.Subtle, new Padding(0, 3, 12, 3)), v);
            return v;
        }

        public void AddHeader(string text)
        {
            var header = NewLabel(text, Theme.Text, new Padding(0, 12, 0, 4));
            header.Font = HeaderFont;
            AddRow(header, null);
        }

        public void AddNote(string text) { AddRow(NewLabel(text, Theme.Subtle, new Padding(0, 12, 0, 0), ScalePx(280)), null); }
    }
}

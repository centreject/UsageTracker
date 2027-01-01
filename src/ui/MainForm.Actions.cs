using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>통계 창: 목록 오른쪽 클릭 메뉴 동작(이름 바꾸기·숨기기·합치기·즐겨찾기·삭제)과 창 활성화.</summary>
    partial class MainForm
    {

        void BuildMenu()
        {
            miRename = new ToolStripMenuItem("이름 바꾸기", null, (s, e) => Rename()) { ShortcutKeyDisplayString = "F2" };
            miHide = new ToolStripMenuItem("숨기기", null, (s, e) => ToggleHidden());
            miFavorite = new ToolStripMenuItem("즐겨찾기에 추가", null, (s, e) => ToggleFavorite(SelectedKeys()));
            miMerge = new ToolStripMenuItem("합치기...", null, (s, e) => Merge());
            miUnmerge = new ToolStripMenuItem("합치기 해제", null, (s, e) => Unmerge());
            miExclude = new ToolStripMenuItem("앞으로 기록하지 않기...", null, (s, e) => ExcludeApps());
            miDelete = new ToolStripMenuItem("기록 삭제...", null, (s, e) => DeleteRecords()) { Tag = "danger" };
            menu.Items.AddRange(new ToolStripItem[] { miRename, miFavorite, miHide, new ToolStripSeparator(), miMerge, miUnmerge, new ToolStripSeparator(), miExclude, miDelete });
            menu.Opening += (s, e) =>
            {
                var picked = SelectedKeys();
                if (picked.Count == 0) { e.Cancel = true; return; }
                bool hiddenRow = picked.Contains(HiddenKey);
                var keys = Expand(picked);
                bool one = picked.Count == 1;
                miRename.Enabled = one && !hiddenRow;
                miHide.Text = hiddenRow && one ? "모두 숨김 해제" : (keys.All(k => catalog.IsHidden(k)) ? "숨김 해제" : "숨기기");
                miMerge.Enabled = picked.Count >= 2 && !hiddenRow;
                miFavorite.Enabled = !hiddenRow;
                miFavorite.Text = picked.All(k => catalog.IsFavorite(k)) ? "즐겨찾기 해제" : "즐겨찾기에 추가";
                miUnmerge.Visible = one && AppCatalog.IsGroup(picked[0]);
                var targetIds = ExpandToAppIds(keys);
                bool allExcluded = targetIds.Count > 0 && targetIds.All(id => excludedIds.Contains(id));
                miExclude.Enabled = !hiddenRow && !allExcluded;
                miExclude.Text = allExcluded ? "이미 기록 제외됨" : "앞으로 기록하지 않기...";
                miDelete.Text = hiddenRow && one ? "숨긴 앱 " + keys.Count + "개의 기록 모두 삭제..."
                              : one ? "이 앱의 기록 삭제..." : "선택한 " + keys.Count + "개 앱의 기록 삭제...";
            };
        }

        List<string> ExpandToAppIds(IEnumerable<string> keys)
        {
            var ids = new List<string>();
            foreach (var k in keys)
            {
                if (AppCatalog.IsGroup(k)) ids.AddRange(catalog.Members(k));
                else ids.Add(k);
            }
            return ids;
        }

        List<string> SelectedKeys()
        {
            var l = new List<string>();
            foreach (ListViewItem i in list.SelectedItems) l.Add(((Row)i.Tag).Key);
            return l;
        }

        T RunModal<T>(Func<T> show)
        {
            inDialog = true;
            try { return show(); }
            finally { inDialog = false; }
        }

        bool Save(Action save)
        {
            return SafeSave.Run(save, m => RunModal(() => MessageBox.Show(this, m, WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning)));
        }

        void Rename()
        {
            var keys = SelectedKeys();
            if (keys.Count != 1) return;
            string key = keys[0];
            if (key == HiddenKey) return;
            bool group = AppCatalog.IsGroup(key);
            using (var d = new NameDialog(theme, "이름 바꾸기", group ? "묶음 이름" : "표시할 이름 (비우면 원래 이름)",
                       catalog.DisplayName(key), group ? null : catalog.OriginalName(key)))
            {
                if (RunModal(() => d.ShowDialog(this)) != DialogResult.OK) return;
                if (group && string.IsNullOrWhiteSpace(d.Value)) return;
                catalog.Rename(key, d.Value);
                Save(catalog.Save);
            }
            RefreshData();
        }

        void ToggleFavorite(List<string> keys)
        {
            keys = keys.Where(k => k != HiddenKey).ToList();
            if (keys.Count == 0) return;
            bool fav = !keys.All(k => catalog.IsFavorite(k));
            foreach (var k in keys) catalog.SetFavorite(k, fav);
            Save(catalog.Save);
            RefreshData();
        }

        void ToggleHidden()
        {
            var keys = Expand(SelectedKeys());
            if (keys.Count == 0) return;
            bool hide = !keys.All(k => catalog.IsHidden(k));
            foreach (var k in keys) catalog.SetHidden(k, hide);
            Save(catalog.Save);
            RefreshData();
        }

        void Merge()
        {
            var keys = SelectedKeys();
            if (keys.Count < 2 || keys.Contains(HiddenKey)) return;
            // 기본 이름: 이 기간 활성 시간이 가장 긴 항목의 이름
            var top = rows.Where(r => keys.Contains(r.Key)).OrderByDescending(r => r.Active).First();
            using (var d = new NameDialog(theme, "합치기", keys.Count + "개 항목을 하나로 묶습니다. 묶음 이름:", top.Name, null))
            {
                if (RunModal(() => d.ShowDialog(this)) != DialogResult.OK || string.IsNullOrWhiteSpace(d.Value)) return;
                string g = catalog.Merge(keys, d.Value.Trim());
                Save(catalog.Save);
                RefreshData();
                SelectKey(g);
            }
        }

        void Unmerge()
        {
            var keys = SelectedKeys();
            if (keys.Count != 1 || !AppCatalog.IsGroup(keys[0])) return;
            catalog.Unmerge(keys[0]);
            Save(catalog.Save);
            RefreshData();
        }

        void DeleteRecords()
        {
            var picked = SelectedKeys();
            var keys = Expand(picked);
            if (keys.Count == 0) return;
            var ids = ExpandToAppIds(keys);
            string what = picked.Count == 1 && picked[0] == HiddenKey ? "숨긴 앱 " + keys.Count + "개"
                        : keys.Count == 1 ? "'" + catalog.DisplayName(keys[0]) + "'" : "선택한 " + keys.Count + "개 항목";
            string also = File.Exists(Path.Combine(dataDir, ProcFormat.ListFile)) ? "같은 실행 파일의 프로세스 기록도 함께 지웁니다.\n" : "";
            if (RunModal(() => MessageBox.Show(this, what + "의 모든 기간 사용 기록을 지우시겠습니까?\n" + also + "되돌릴 수 없습니다. 앱은 앞으로도 계속 기록됩니다.",
                    "기록 삭제", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)) != DialogResult.Yes) return;
            try { DataMaintenance.Request(dataDir, DataMaintenance.OpDelete, ids); }
            catch (Exception ex) { RunModal(() => MessageBox.Show(this, "기록을 지우지 못했습니다: " + ex.Message, "기록 삭제")); }
            RefreshData();
        }

        /// <summary>선택한 앱(묶음은 구성 앱)을 앞으로 기록하지 않는다. 지난 기록은 남긴다.</summary>
        void ExcludeApps()
        {
            var picked = SelectedKeys();
            var ids = ExpandToAppIds(Expand(picked));
            if (ids.Count == 0) return;
            string what = ids.Count == 1 ? "'" + catalog.DisplayName(ids[0]) + "'" : ids.Count + "개 앱";
            if (RunModal(() => MessageBox.Show(this, what + "을(를) 앞으로 기록하지 않으시겠습니까?\n지난 기록은 그대로 남습니다. 설정에서 다시 기록하게 할 수 있습니다.",
                    "기록 제외", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)) != DialogResult.Yes) return;
            var settings = new Settings(dataDir);
            var list = settings.Exclude;
            list.AddRange(ids);
            settings.Exclude = list;
            if (Save(settings.Save)) Recorder.Send(Tray.CmdReloadSettings);
            RefreshData();
        }

        /// <summary>error.log에서 오늘 날짜로 시작하는 항목 수 (복구 안내처럼 오류가 아닌 기록은 뺀다).</summary>
        int TodayErrorCount()
        {
            try
            {
                string f = Path.Combine(dataDir, "error.log");
                if (!File.Exists(f)) return 0;
                string prefix = DateTime.Today.ToString("yyyy-MM-dd ", System.Globalization.CultureInfo.InvariantCulture);
                int n = 0;
                foreach (var line in AtomicFile.ReadLinesShared(f))
                    if (line.StartsWith(prefix) && !line.Contains("[recover]")) n++;
                return n;
            }
            catch { return 0; }
        }

        void StartRecorder()
        {
            try
            {
                string args = DevMode ? Program.QuoteArg("--data=" + dataDir) : "";
                Process.Start(Application.ExecutablePath, args);
            }
            catch (Exception ex) { RunModal(() => MessageBox.Show(this, "기록 프로그램을 실행하지 못했습니다: " + ex.Message, WindowTitle)); return; }
            var t = new Timer { Interval = 1500 };
            FormClosedEventHandler onClosed = null;
            onClosed = (s, e) => { t.Stop(); t.Dispose(); };
            FormClosed += onClosed;
            t.Tick += (s, e) => { FormClosed -= onClosed; t.Stop(); t.Dispose(); if (!IsDisposed) RefreshData(); };
            t.Start();
        }

        void OpenSettings()
        {
            using (var f = new SettingsForm(theme, dataDir, DevMode))
            {
                f.StartPosition = FormStartPosition.CenterParent;
                RunModal(() => f.ShowDialog(this));
                if (f.Uninstalled) { uninstalled = true; Close(); return; }
                if (f.DataChanged) RefreshData();
            }
        }

        /// <summary>목록의 실행 시간 열을 보이거나 숨긴다. 숨기면서 그 열로 정렬돼 있었으면 활성 시간 순으로 되돌린다.</summary>
        void SetRunningColumn(bool show)
        {
            showRunning = show;
            if (list.Columns.Count < 4) return;
            fittingColumns = true;
            try { list.Columns[2].Width = show ? runningColWidth : 0; }
            finally { fittingColumns = false; }
            if (!show && sortCol == 2) { sortCol = 1; sortAsc = false; if (sum != null) Populate(SelectedKeys()); }
            FitNameColumn();
            list.Invalidate();
        }

        /// <summary>배치가 끝난 뒤(세로 스크롤바가 생기거나 없어진 뒤) 한 번 더 맞춘다.</summary>
        void FitNameColumnLater()
        {
            if (IsHandleCreated) BeginInvoke((Action)(() => { if (!IsDisposed) FitNameColumn(); }));
        }

        void FitNameColumn()
        {
            // 줄 하나도 들어가지 않는 높이에서는 맞추지 않는다: 세로 스크롤바가 생겼다 없어졌다 하며 끝없이 되풀이될 수 있다
            if (list.Columns.Count < 4 || list.ClientSize.Width <= 0 || list.ClientSize.Height < ScalePx(48)) return;
            // 가로 스크롤바를 숨기므로 좁은 창에서도 오른쪽 열이 화면 밖으로 밀리지 않게 한다:
            // 이름 열을 최소 폭까지 줄이고, 그래도 모자라면 비율 열(막대)을 숫자 자리만 남기고 줄인다. 넓어지면 원래 너비로
            int avail = list.ClientSize.Width - 4;
            int fixedW = list.Columns[1].Width + list.Columns[2].Width;
            int minName = ScalePx(80);
            int ratio = ratioColWidth;
            int w = avail - fixedW - ratio;
            if (w < minName)
            {
                if (ratioTextWidth == 0) ratioTextWidth = TextRenderer.MeasureText("100.0%", list.Font).Width;
                int minRatio = Math.Min(ratioColWidth, Math.Max(ScalePx(70), ratioTextWidth + ScalePx(16)));
                ratio = Math.Max(minRatio, avail - fixedW - minName);
                w = Math.Max(minName, avail - fixedW - ratio);
            }
            bool changed = list.Columns[3].Width != ratio || list.Columns[0].Width != w;
            fittingColumns = true;
            if (changed) list.BeginUpdate();   // 열 하나를 바꿀 때마다 목록 전체를 바로 다시 그린다: 다 바꾼 뒤 한 번만
            try
            {
                if (list.Columns[3].Width != ratio) list.Columns[3].Width = ratio;
                if (list.Columns[0].Width != w) list.Columns[0].Width = w;
                // 너비가 같아도 다시 알린다: 세로 스크롤바가 생긴 뒤 목록이 가로 스크롤바를 다시 계산하지 않아,
                // 열이 다 들어가는데도 쓸모없는 가로 스크롤바가 남는다
                else if (list.IsHandleCreated) Native.SendMessage(list.Handle, 0x101E /*LVM_SETCOLUMNWIDTH*/, IntPtr.Zero, (IntPtr)w);
            }
            finally { if (changed) list.EndUpdate(); fittingColumns = false; }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) { RefreshData(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.F) { if (procMode) proc.FocusSearch(); else { searchBox.Focus(); searchBox.SelectAll(); } e.Handled = true; }
            else if (e.KeyCode == Keys.F2 && list.Focused) { Rename(); e.Handled = true; }
            else if (e.Alt && e.KeyCode == Keys.Left) { MovePeriod(-1); e.Handled = true; }
            else if (e.Alt && e.KeyCode == Keys.Right) { MovePeriod(1); e.Handled = true; }
            // 목록 글자 크기: Ctrl+0 기본, Ctrl+= / Ctrl+- 한 단계 (검색칸에서는 글자 편집이 우선)
            else if (e.Control && !e.Alt && !(ActiveControl is TextBox) && (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0))
            { SetListZoom(100); e.Handled = e.SuppressKeyPress = true; }
            else if (e.Control && !e.Alt && !(ActiveControl is TextBox) && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add))
            { SetListZoom(listZoom + UiPrefs.ZoomStep); e.Handled = e.SuppressKeyPress = true; }
            else if (e.Control && !e.Alt && !(ActiveControl is TextBox) && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract))
            { SetListZoom(listZoom - UiPrefs.ZoomStep); e.Handled = e.SuppressKeyPress = true; }
            // Z (Ctrl+Z도): 타임라인 확대 한 단계 되돌리기. 검색칸에 글자를 칠 때는 빼고
            else if (e.KeyCode == Keys.Z && !e.Alt && !e.Shift && !(ActiveControl is TextBox) && period == Period.Day && timeline.Visible)
            {
                if (timeline.Undo()) { e.Handled = true; e.SuppressKeyPress = true; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (Opened) RefreshIfCurrent();   // 다시 앞으로 올 때 최신으로 (처음 뜰 때는 Load에서 방금 읽었다: 또 읽으면 그만큼 늦게 그려진다)
        }

        /// <summary>최소화를 풀면 쉬는 동안 밀린 새로 고침을 한다. 활성화 없이 되돌아올 수도 있어(Win+D 등) OnActivated만으로는 모자란다.</summary>
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Normal) normalDpi = DeviceDpi;
            if (!refreshSkipped || WindowState == FormWindowState.Minimized) return;
            refreshSkipped = false;
            BeginInvoke((Action)RefreshIfCurrent);
        }
    }
}

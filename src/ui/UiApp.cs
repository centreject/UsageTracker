using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>화면 모드 진입점. 창을 닫으면 프로세스가 끝나 메모리를 모두 돌려준다.</summary>
    static class UiApp
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        public static int Run(string dataDir, string[] args)
        {
            Recorder.DataDir = dataDir;
            int view = 0; string select = null;
            bool settingsOnly = false, devMode = false, favOnly = false, updateCheck = false, manual = false, autoYes = false;
            string search = null;
            foreach (var a in args)
            {
                if (a.StartsWith("--view=")) int.TryParse(a.Substring(7), out view);
                else if (a.StartsWith("--select=")) select = a.Substring(9);
                else if (a == "--settings") settingsOnly = true;
                else if (a == "--favonly") favOnly = true;
                else if (a.StartsWith("--search=")) search = a.Substring(9);
                else if (a.StartsWith("--theme=")) Theme.Forced = a.Substring(8);
                else if (a.StartsWith("--data=")) devMode = true;
                else if (a == "--update-check") updateCheck = true;
                else if (a == "--manual") manual = true;
                else if (a == "--yes") autoYes = true;   // 시험용: 팝업 없이 바로 업데이트 (시험 폴더 --data=와 함께일 때만)
            }

            // 시험 폴더(--data=)로 연 창·설정·업데이트 확인은 폴더마다 분리해 설치본과 서로 막지 않게 한다
            string suffix = devMode ? "." + Program.Fnv(dataDir.TrimEnd('\\').ToLowerInvariant()) : "";

            if (updateCheck)
            {
                // 일주일에 한 번 기록 모드가 띄우거나(자동), 설정의 "지금 확인"(manual)으로 띄운다. 끝나면 바로 종료.
                bool first;
                using (var m = new Mutex(true, "Local\\UsageTracker.Update" + suffix, out first))
                {
                    if (!first) { if (manual && !devMode) Activate("업데이트 - 사용 시간 기록"); return 0; }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.ThreadException += (s, e) => ErrorLog.Write("ui", e.Exception);
                    return Updater.Run(dataDir, manual, devMode, autoYes && devMode);
                }
            }

            if (settingsOnly)
            {
                // 트레이 "설정...": 설정 창만 띄운다 (메인 창과 따로)
                bool first;
                using (var m = new Mutex(true, "Local\\UsageTracker.Settings" + suffix, out first))
                {
                    if (!first) { if (!devMode) Activate("설정 - 사용 시간 기록"); return 0; }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.ThreadException += (s, e) => ErrorLog.Write("ui", e.Exception);
                    Application.Run(new SettingsForm(Theme.FromSystem(), dataDir, devMode));
                }
                return 0;
            }
            bool created;
            string uiMutex = "Local\\UsageTracker.UI" + suffix;
            using (var mutex = new Mutex(true, uiMutex, out created))
            {
                if (!created)
                {
                    // 이미 열려 있으면 그 창을 앞으로
                    if (!devMode) Activate(MainForm.WindowTitle);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => ErrorLog.Write("ui", e.Exception);
                Application.Run(new MainForm(dataDir) { InitialView = view, InitialSelect = select, DevMode = devMode, InitialFavOnly = favOnly, InitialSearch = search });
            }
            return 0;
        }

        static void Activate(string title)
        {
            IntPtr h = FindWindow(null, title);
            if (h != IntPtr.Zero)
            {
                if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
                SetForegroundWindow(h);
            }
        }
    }
}

using System;
using System.Threading;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>화면 모드 진입점. 창을 닫으면 프로세스가 끝나 메모리를 모두 돌려준다.</summary>
    static class UiApp
    {
        public static int Run(string dataDir, string[] args)
        {
            Recorder.DataDir = dataDir;
            int view = -1; string select = null;
            bool settingsOnly = false, devMode = false, favOnly = false, updateCheck = false, manual = false, autoYes = false;
            string search = null;
            bool procTab = false;
            foreach (var a in args)
            {
                if (a.StartsWith("--view=")) { int v; if (int.TryParse(a.Substring(7), out v) && v >= 0 && v < 4) view = v; }
                else if (a.StartsWith("--select=")) select = a.Substring(9);
                else if (a == "--settings") settingsOnly = true;
                else if (a == "--favonly") favOnly = true;
                else if (a == "--tab=proc") procTab = true;
                else if (a.StartsWith("--search=")) search = a.Substring(9);
                else if (a.StartsWith("--theme=")) Theme.Forced = a.Substring(8);
                else if (a.StartsWith("--data=") && a.Substring(7).Trim().Length > 0) devMode = true;
                else if (a == "--update-check") updateCheck = true;
                else if (a == "--manual") manual = true;
                else if (a == "--yes") autoYes = true;   // 시험용: 팝업 없이 바로 업데이트 (시험 폴더 --data=와 함께일 때만)
            }

            if (!settingsOnly && !updateCheck)
            {
                // 통계 창을 띄울 때 쓰는 코드의 목록을 ui.jit에 적어 두고, 다음부터 여러 코어가 미리 준비하게 한다 (.NET 기능. 여는 시간 약 0.1초 단축)
                System.Runtime.ProfileOptimization.SetProfileRoot(dataDir);
                System.Runtime.ProfileOptimization.StartProfile("ui.jit");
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
                Application.Run(new MainForm(dataDir) { InitialView = view, InitialSelect = select, DevMode = devMode, InitialFavOnly = favOnly, InitialSearch = search, InitialProc = procTab });
            }
            return 0;
        }

        static void Activate(string title)
        {
            IntPtr h = Native.FindWindow(null, title);
            if (h != IntPtr.Zero)
            {
                if (Native.IsIconic(h)) Native.ShowWindow(h, 9 /*SW_RESTORE*/);
                Native.SetForegroundWindow(h);
            }
        }
    }
}

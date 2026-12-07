using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace UsageTracker
{
    /// <summary>
    /// 설치 프로그램(installer\UsageTracker.iss, Inno Setup)이 남긴 "설정 → 앱" 등록 정보와 제거 때의 정리.
    /// 설치 위치는 현재 사용자 폴더(%LOCALAPPDATA%\Programs\UsageTracker)라 관리자 권한이 필요 없다.
    /// zip으로 받아 다른 폴더에서 실행한 경우에는 등록 정보가 없거나 위치가 달라 아무것도 하지 않는다.
    /// </summary>
    static class InstallInfo
    {
        /// <summary>UsageTracker.iss의 AppId와 같아야 한다 (등록 키 이름 = AppId + "_is1").</summary>
        public const string AppId = "{8369FD7B-4D18-43DA-828B-40A7D6973883}";
        const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId + "_is1";

        /// <summary>이 exe가 설치 프로그램이 설치한 위치에서 실행 중이면 제거 프로그램(unins000.exe) 경로, 아니면 null.</summary>
        public static string Uninstaller(string exePath)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null || !SameDir(k.GetValue("InstallLocation") as string, exePath)) return null;
                    string u = Unquote(k.GetValue("UninstallString") as string);
                    return u != null && File.Exists(u) ? u : null;
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// 앱이 스스로 업데이트하면(zip으로 exe만 교체) 앱 목록의 버전이 설치 때 그대로 남으므로,
        /// 설치 위치에서 실행될 때 지금 버전으로 맞춘다.
        /// </summary>
        public static void SyncVersion(string exePath, string version)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                {
                    if (k == null || !SameDir(k.GetValue("InstallLocation") as string, exePath)) return;
                    if (!string.Equals(k.GetValue("DisplayVersion") as string, version, StringComparison.Ordinal))
                        k.SetValue("DisplayVersion", version);
                }
            }
            catch (Exception ex) { ErrorLog.Write("install-info", ex); }
        }

        /// <summary>설치 위치(InstallLocation, 끝에 \가 붙어 있음)가 exe가 있는 폴더와 같은지.</summary>
        internal static bool SameDir(string installLocation, string exePath)
        {
            if (string.IsNullOrEmpty(installLocation) || string.IsNullOrEmpty(exePath)) return false;
            try
            {
                string a = Path.GetFullPath(installLocation).TrimEnd('\\');
                string b = Path.GetFullPath(Path.GetDirectoryName(exePath)).TrimEnd('\\');
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        internal static string Unquote(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                return end > 1 ? s.Substring(1, end - 1) : null;
            }
            return s;
        }

        /// <summary>
        /// 제거 프로그램이 파일을 지우기 전에 부른다 (--uninstall-cleanup):
        /// 기록 모드를 저장 후 종료시키고 자동 시작·시작 메뉴 바로가기를 지운 뒤, 같은 exe로 열린 통계·설정·업데이트 프로세스를 닫는다.
        /// 기록 데이터는 여기서 지우지 않는다 (제거 프로그램이 사용자에게 물어본다).
        /// </summary>
        public static int UninstallCleanup(string dataDir, string exePath)
        {
            if (RecorderLink.RequestClose(dataDir))
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 10000 && RecorderLink.Find(dataDir) != IntPtr.Zero)
                    System.Threading.Thread.Sleep(100);
                if (RecorderLink.Find(dataDir) == IntPtr.Zero)
                    System.Threading.Thread.Sleep(150);   // 창 해제 직후 프로세스 종료·파일 잠금 해제 여유
            }

            // 기록 모드를 먼저 끝낸 뒤 등록을 지워, 종료 직전 설정 다시 읽기로 자동 시작이 되살아나지 않게 한다
            AutoStart.Apply(false, exePath);
            StartMenu.Remove();

            int self = Process.GetCurrentProcess().Id;
            string fullExe;
            try { fullExe = Path.GetFullPath(exePath); }
            catch { fullExe = exePath; }
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == self || p.HasExited) continue;
                        if (!string.Equals(Path.GetFullPath(p.MainModule.FileName), fullExe, StringComparison.OrdinalIgnoreCase)) continue;
                        CloseProcessGracefully(p, 5000);
                    }
                    catch { }   // 이미 끝났거나 접근할 수 없는 프로세스
                }
            }
            return 0;
        }

        /// <summary>
        /// 대상 프로세스의 보이는 최상위 창에 WM_CLOSE를 보낸다.
        /// 모달 대화상자(GW_OWNER != 0)가 열려 있으면 소유자 창은 WM_CLOSE를 무시하므로 모달 창부터 닫는다.
        /// 보낸 창이 있으면 true.
        /// </summary>
        internal static bool CloseProcessWindows(uint pid)
        {
            var owned = new System.Collections.Generic.List<IntPtr>();
            var root = new System.Collections.Generic.List<IntPtr>();
            Native.EnumWindows((h, _) =>
            {
                if (Native.WindowPid(h) == pid && Native.IsWindowVisible(h))
                {
                    if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) owned.Add(h);
                    else root.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            var targets = owned.Count > 0 ? owned : root;
            foreach (var h in targets) Native.PostMessage(h, RecorderLink.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            return targets.Count > 0;
        }

        static void CloseProcessGracefully(Process p, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            uint pid = (uint)p.Id;
            while (!p.HasExited && sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!CloseProcessWindows(pid))
                {
                    // 보이는 창이 없는 프로세스(--update-check 다운로드 중 등)는 잠시만 기다리고 강제 종료
                    p.WaitForExit(300);
                    break;
                }
                if (p.WaitForExit(200))
                {
                    System.Threading.Thread.Sleep(150);   // 작업 폴더({app}) 핸들 해제 여유
                    return;
                }
            }
            if (!p.HasExited)
            {
                try { p.Kill(); p.WaitForExit(2000); } catch { }
            }
        }
    }
}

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
        /// 자동 시작·시작 메뉴 바로가기를 지우고, 기록 모드를 저장 후 종료시키고, 같은 exe로 열린 통계·설정 창을 닫는다.
        /// 기록 데이터는 여기서 지우지 않는다 (제거 프로그램이 사용자에게 물어본다).
        /// </summary>
        public static int UninstallCleanup(string dataDir, string exePath)
        {
            AutoStart.Apply(false, exePath);
            StartMenu.Remove();

            if (RecorderLink.RequestClose(dataDir))
            {
                var until = DateTime.Now.AddSeconds(10);
                while (DateTime.Now < until && RecorderLink.Find(dataDir) != IntPtr.Zero)
                    System.Threading.Thread.Sleep(100);
            }

            int self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == self || !string.Equals(p.MainModule.FileName, exePath, StringComparison.OrdinalIgnoreCase)) continue;
                        if (p.CloseMainWindow()) p.WaitForExit(5000);
                    }
                    catch { }   // 이미 끝났거나 접근할 수 없는 프로세스
                }
            }
            return 0;
        }
    }
}

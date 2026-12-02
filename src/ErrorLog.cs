using System;
using System.IO;
using System.Text;

namespace UsageTracker
{
    /// <summary>
    /// 오류만 기록한다. 평소에는 아무것도 쓰지 않는다.
    /// 파일이 1MB를 넘으면 error.log.old로 돌리고 새로 시작한다.
    /// </summary>
    static class ErrorLog
    {
        const long MaxBytes = 1024 * 1024;
        static string path;

        /// <summary>이번 실행에서 생긴 오류 수 (트레이 메뉴 표시용).</summary>
        public static int Count { get; private set; }
        public static string FilePath { get { return path; } }

        public static void Init(string dataDir)
        {
            path = Path.Combine(dataDir, "error.log");
        }

        public static void Write(string context, Exception ex)
        {
            // 복구 안내([recover])는 정상 복구 기록이므로 트레이 오류 수에 넣지 않는다 (통계 창 TodayErrorCount·health-report와 동일)
            if (!string.Equals(context, "recover", StringComparison.OrdinalIgnoreCase)) Count++;
            try
            {
                if (path == null) return;
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    // 지우지 않고 error.log.old로 한 번 돌려 둔다 (직전 기록을 남김)
                    string old = path + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
                File.AppendAllText(path,
                    SessionFormat.FormatTime(DateTime.Now) + " [" + context + "] " + ex + Environment.NewLine,
                    AtomicFile.Utf8NoBom);
            }
            catch { }
        }
    }
}

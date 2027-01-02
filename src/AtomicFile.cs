using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace UsageTracker
{
    /// <summary>데이터 폴더 파일 읽기·쓰기 (기록 모드와 화면 모드가 같은 파일을 동시에 다룬다).</summary>
    static class AtomicFile
    {
        public static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>임시 파일에 쓰고 디스크에 내린 뒤 MoveFileEx로 바꿔치기해, 읽기 중 충돌과 도중 전원 차단 손상을 막는다.</summary>
        public static void WriteAllText(string path, string text) { Write(path, sw => sw.Write(text)); }

        /// <summary>
        /// 줄마다 map을 거쳐 바꿔 쓴다 (null이면 그 줄을 지운다). 바뀌는 줄이 없으면 파일을 건드리지 않고 false.
        /// 한 줄씩만 메모리에 올리므로 기록 모드에서 큰 파일을 고쳐도 메모리가 늘지 않는다.
        /// </summary>
        public static bool RewriteLines(string path, Func<string, string> map)
        {
            bool changed = false;
            foreach (var line in ReadLinesShared(path)) if (!ReferenceEquals(map(line), line)) { changed = true; break; }
            if (!changed) return false;
            Write(path, sw =>
            {
                foreach (var line in ReadLinesShared(path))
                {
                    string r = map(line);
                    if (r != null) sw.Write(r + "\r\n");
                }
            });
            return true;
        }

        static void Write(string path, Action<StreamWriter> content)
        {
            // 임시 파일 이름을 쓸 때마다 달리해, 두 프로세스(기록 모드·화면 모드)가 같은 파일을 동시에 저장해도 서로의 임시 파일을 건드리지 않게 한다
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, Utf8NoBom))
                {
                    content(sw);
                    sw.Flush();
                    fs.Flush(true);
                }
                // 우선 MoveFileEx(REPLACE_EXISTING)로 1단계 교체.
                // 대상 파일이 ReadLinesShared(FileShare.Delete)로 열려 있어 ERROR_ACCESS_DENIED(5)가 나면,
                // 기존 파일을 임시 이름으로 먼저 옮긴 뒤(열린 파일 이름 변경은 NTFS에서 즉시 허용) 새 파일을 제자리에 두고 구 파일을 delete-on-close 삭제한다.
                int lastErr = 0, lastHr = 0;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (Native.MoveFileEx(tmp, path, Native.MOVEFILE_REPLACE_EXISTING)) return;
                    lastErr = Marshal.GetLastWin32Error();
                    lastHr = Marshal.GetHRForLastWin32Error();
                    if (lastErr != 32 /*ERROR_SHARING_VIOLATION*/ && lastErr != 5 /*ERROR_ACCESS_DENIED*/) break;
                    if (TrySwapViaBackup(tmp, path)) return;
                    Thread.Sleep(20 * (attempt + 1));
                }
                throw new IOException("파일을 교체하지 못했습니다: " + path + " (Win32 오류 " + lastErr + ")", lastHr);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        static bool TrySwapViaBackup(string tmp, string path)
        {
            string old = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".old";
            if (!Native.MoveFileEx(path, old, 0)) return false;
            if (Native.MoveFileEx(tmp, path, 0))
            {
                try { File.Delete(old); } catch { }   // 열린 리더가 닫히는 즉시 NTFS가 정리 (delete-on-close)
                return true;
            }
            // 롤백
            Native.MoveFileEx(old, path, 0);
            return false;
        }

        /// <summary>파일이 줄바꿈으로 끝나는지 (빈 파일도 true). 아니면 쓰던 중 전원이 꺼져 끝줄이 잘리거나 0으로 채워진 것이다.</summary>
        public static bool EndsWithNewLine(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length == 0) return true;
                fs.Seek(-1, SeekOrigin.End);
                return fs.ReadByte() == '\n';
            }
        }

        /// <summary>다른 프로세스가 덧붙여 쓰는 중에도 충돌 없이 읽는다.</summary>
        public static List<string> ReadAllLinesShared(string path)
        {
            return new List<string>(ReadLinesShared(path));
        }

        /// <summary>ReadAllLinesShared와 같지만 한 줄씩 읽는다 (큰 기록 파일용).</summary>
        public static IEnumerable<string> ReadLinesShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                string line;
                while ((line = sr.ReadLine()) != null) yield return line;
            }
        }
    }

    /// <summary>key=value 형식 파일 (settings.ini, ui.ini, update.ini).</summary>
    static class IniFile
    {
        /// <summary>
        /// 파일 순서대로 (키, 값) 쌍을 돌려준다. '='가 없거나 맨 앞인 줄은 건너뛰고, 키와 값의 앞뒤 공백은 지운다.
        /// 같은 키가 여러 번 나오면 모두 돌려준다 (어느 것을 쓸지는 부르는 쪽이 정한다).
        /// </summary>
        public static List<KeyValuePair<string, string>> Read(string path)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (var line in AtomicFile.ReadAllLinesShared(path))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) list.Add(new KeyValuePair<string, string>(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim()));
            }
            return list;
        }

        /// <summary>Read 결과를 사전으로 (키 대소문자 무시, 같은 키는 뒤의 값).</summary>
        public static Dictionary<string, string> ReadDictionary(string path)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Read(path)) d[kv.Key] = kv.Value;
            return d;
        }
    }
}

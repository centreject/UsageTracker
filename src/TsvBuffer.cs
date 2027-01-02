using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UsageTracker
{
    /// <summary>기록 파일에 덧붙일 줄을 파일별로 모아 두었다가 저장할 때 한꺼번에 쓴다 (사용 기록과 프로세스 기록이 함께 쓴다).</summary>
    sealed class TsvBuffer
    {
        readonly SortedDictionary<string, StringBuilder> pending = new SortedDictionary<string, StringBuilder>(StringComparer.Ordinal);
        readonly HashSet<string> appended = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 이 실행에서 이어 쓴 파일

        public StringBuilder For(string file)
        {
            StringBuilder sb;
            if (!pending.TryGetValue(file, out sb)) { sb = new StringBuilder(); pending[file] = sb; }
            return sb;
        }

        /// <summary>모아 둔 줄을 쓴다. 파일마다 쓴 즉시 버퍼에서 뺀다: 중간 파일에서 실패해도 이미 쓴 파일을 다음 저장 때 다시 쓰지 않게.</summary>
        public void Write()
        {
            foreach (var f in new List<string>(pending.Keys))
            {
                string text = pending[f].ToString();
                if (text.Length > 0) Append(f, text);
                pending.Remove(f);
            }
        }

        /// <summary>
        /// 줄을 바로 덧붙인다 (새 파일이면 형식 버전 줄부터). 이 실행에서 처음 이어 쓰는 파일은 끝줄이 온전한지 먼저 본다:
        /// 깨진 끝줄에 그대로 이어 쓰면 처음 쓰는 줄까지 함께 버려진다.
        /// </summary>
        public void Append(string f, string lines)
        {
            if (!File.Exists(f)) lines = SessionFormat.VersionTag + "\t" + SessionFormat.Version + "\r\n" + lines;
            else if (!appended.Contains(f) && !AtomicFile.EndsWithNewLine(f)) lines = "\r\n" + lines;
            File.AppendAllText(f, lines, AtomicFile.Utf8NoBom);
            appended.Add(f);
        }

        /// <summary>모아 둔 줄을 버린다 (전체 초기화).</summary>
        public void Clear() { pending.Clear(); }
    }
}

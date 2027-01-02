using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UsageTracker
{
    /// <summary>
    /// 기록 삭제·초기화. 파일에 쓰는 쪽이 하나뿐이도록, 기록 모드가 실행 중이면 기록 모드가 직접 한다
    /// (화면 모드는 RecorderLink로 요청만 보낸다). 기록 모드가 꺼져 있으면 화면 모드가 직접 한다.
    /// </summary>
    static class DataMaintenance
    {
        public const int OpDelete = RecorderLink.OpDelete, OpReset = RecorderLink.OpReset;

        /// <summary>해당 앱들의 활성·실행 구간(열림 표시 포함)을 모든 월 파일에서 지운다. 지운 줄 수를 돌려준다.</summary>
        public static int DeleteApps(string dir, ICollection<string> ids)
        {
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            int removed = 0;
            foreach (var f in Directory.GetFiles(dir, SessionFormat.FilePattern))
            {
                var sb = new StringBuilder();
                int before = removed;
                foreach (var line in AtomicFile.ReadLinesShared(f))
                {
                    var p = line.Split('\t');
                    bool drop = (SessionFormat.IsClosed(p) && IsAppKind(p[0][0]) && set.Contains(p[3]))
                             || (SessionFormat.IsOpen(p) && IsAppKind(p[1][0]) && set.Contains(p[3]));
                    if (drop) removed++;
                    else sb.Append(line).Append("\r\n");
                }
                if (removed != before) AtomicFile.WriteAllText(f, sb.ToString());
            }
            DeleteCollisionRows(dir, set);
            return removed;
        }

        /// <summary>지운 앱의 앱 ID 충돌 기록(경로·이름)도 지운다. 지운 앱의 흔적이 남지 않게. 지운 줄 수는 위 결과에 넣지 않는다.</summary>
        static void DeleteCollisionRows(string dir, HashSet<string> ids)
        {
            string f = Path.Combine(dir, AppResolver.CollisionFile);
            if (!File.Exists(f)) return;
            var sb = new StringBuilder();
            bool changed = false;
            foreach (var line in AtomicFile.ReadLinesShared(f))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && ids.Contains(p[1])) { changed = true; continue; }
                sb.Append(line).Append("\r\n");
            }
            if (!changed) return;
            if (sb.Length == 0) File.Delete(f);
            else AtomicFile.WriteAllText(f, sb.ToString());
        }

        /// <summary>기록 모드 없이, 그 앱들의 프로세스 기록(1분·1시간 요약·실행)을 지운다.</summary>
        static void DeleteProcesses(string dir, ICollection<string> ids)
        {
            var info = new SessionWriter(dir).LoadAppInfo();
            ProcFiles.Delete(dir, ProcFiles.PathsOf(ids, id => { AppInfo a; return info.TryGetValue(id, out a) ? a.Path : null; }), DateTime.Now);
        }

        /// <summary>앱별 구간(활성·실행)인지. PC 켜짐·사용 구간은 앱과 무관해서 지우지 않는다.</summary>
        static bool IsAppKind(char kind) { return kind == 'A' || kind == 'R'; }

        /// <summary>모든 기록과 앱 정보·이름·묶음·아이콘을 지운다. 설정(settings.ini)은 남긴다.</summary>
        public static void ResetAll(string dir)
        {
            ProcFiles.Reset(dir);   // 정리 프로세스와 겹치면 여기서 멈춘다: 아무것도 지우기 전에
            foreach (var f in Directory.GetFiles(dir, SessionFormat.FilePattern)) File.Delete(f);
            foreach (var name in new[] { "appinfo.tsv", "apps.tsv", "groups.tsv", AppResolver.CollisionFile, Ui.IconStore.FileName })
            {
                string f = Path.Combine(dir, name);
                if (File.Exists(f)) File.Delete(f);
            }
        }

        /// <summary>
        /// 기록 모드에 삭제·초기화를 요청한다. 기록 모드가 없을 때만 직접 처리한다.
        /// 기록 모드 창이 있는데 응답하지 않으면 직접 고치지 않고 실패로 알린다
        /// (기록 모드가 덧붙이는 중에 파일을 바꿔치기하면 그 사이 줄이 사라지고, 늦게 도착한 요청을 기록 모드가 또 처리할 수 있다).
        /// </summary>
        public static void Request(string dir, int op, ICollection<string> ids)
        {
            RequestNow(dir, op, ids);
            // 기록 모드가 처리했으면 기록 모드가 띄운다
            if (RecorderLink.Find(dir) == IntPtr.Zero && ProcFiles.PurgePending(dir)) Program.StartClean(dir, System.Reflection.Assembly.GetExecutingAssembly().Location, true);
        }

        static void RequestNow(string dir, int op, ICollection<string> ids)
        {
            if (RecorderLink.Find(dir) != IntPtr.Zero)
            {
                if (RecorderLink.SendData(dir, op, ids)) return;   // 기록 모드가 처리함
                throw new IOException("기록 프로그램이 응답하지 않습니다. 잠시 뒤 다시 시도해 주십시오.");
            }
            if (op == OpDelete)
            {
                DeleteProcesses(dir, ids);
                DeleteApps(dir, ids);
            }
            else if (op == OpReset) ResetAll(dir);
        }
    }
}

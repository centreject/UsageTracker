using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace UsageTracker
{
    /// <summary>목록(proc-list.tsv)의 프로그램 하나.</summary>
    sealed class ProcProgram
    {
        public int Id;
        public string Name = "", Path = "";   // 경로가 없으면 ""
        public DateTime FirstSeen;
        public bool First;                    // 기능을 켰을 때 이미 돌고 있었음
        public bool Deleted;                  // 지운 번호 (다시 쓰지 않는다)

        /// <summary>같은 프로그램인지 가리는 값: 경로. 경로를 읽지 못한 것은 이름으로 묶되 경로가 있는 것과 섞지 않는다.</summary>
        public string Key { get { return Path.Length == 0 ? "?" + Name : Path; } }

        /// <summary>프로세스가 어느 프로그램인지. 실행 파일이 원래 없는 커널 프로세스(System, Registry, Memory Compression 등)는 하나로 묶는다. 이름은 꾸밀 수 있으므로 부모까지 본다.</summary>
        public static ProcProgram Identify(ProcSample s, Func<uint, string> pathOf)
        {
            string path = s.Path ?? pathOf(s.Pid);
            if (path != null) return new ProcProgram { Name = ProcFiles.FileName(path), Path = path };
            if (s.Pid == 4 || s.ParentPid == 4) return new ProcProgram { Name = ProcFormat.KernelName, Path = ProcFormat.KernelPath };
            return new ProcProgram { Name = string.IsNullOrEmpty(s.Name) ? "?" : s.Name };
        }
    }

    /// <summary>프로세스 기록 파일의 목록 읽기·앱 기록 삭제·전체 초기화.</summary>
    static class ProcFiles
    {
        public static List<ProcProgram> LoadList(string dir)
        {
            var list = new List<ProcProgram>();
            string f = Path.Combine(dir, ProcFormat.ListFile);
            if (!File.Exists(f)) return list;
            foreach (var line in AtomicFile.ReadLinesShared(f))
            {
                var p = line.Split('\t');
                int id;
                if (!ProcFormat.TryInt(p[0], out id) || id < 1) continue;   // 버전 줄, 깨진 줄
                var g = new ProcProgram { Id = id };
                if (p.Length < 5 || !SessionFormat.TryParseTime(p[3], out g.FirstSeen)) g.Deleted = true;
                else { g.Name = p[1]; g.Path = p[2]; g.First = p[4] == "1"; }
                list.Add(g);
            }
            return list;
        }

        /// <summary>지운 번호들. 지난 파일에 줄이 아직 남아 있어도 읽지 않는다.</summary>
        public static HashSet<int> DeletedIds(string dir)
        {
            var set = new HashSet<int>();
            foreach (var g in LoadList(dir)) if (g.Deleted) set.Add(g.Id);
            return set;
        }

        /// <summary>
        /// 앱들의 프로세스 기록을 가리키는 경로. 같은 이름의 다른 폴더 프로그램은 들지 않는다.
        /// 실행기(python·java 등)로 도는 앱은 뺀다: 그 경로로 막거나 지우면 같은 실행기로 도는 모든 것이 사라진다.
        /// </summary>
        public static HashSet<string> PathsOf(IEnumerable<string> ids, Func<string, string> pathOf)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                string path = pathOf(id);
                if (string.IsNullOrEmpty(path) || path.IndexOf('\\') < 0 || HostApps.IsHost(FileName(path))) continue;
                set.Add(path);
            }
            return set;
        }

        public static string FileName(string path) { return path.Substring(path.LastIndexOf('\\') + 1); }

        /// <summary>
        /// 정리 프로세스(ProcCleaner)와 서로의 파일을 덮어쓰지 않게, 파일을 바꿔 쓰거나 지우는 동안만 잡는 잠금. 데이터 폴더마다 따로다.
        /// 통계 창은 삭제 요청의 답을 10초까지만 기다리므로 그보다 짧게 기다린다.
        /// </summary>
        public static void Locked(string dir, Action action)
        {
            using (var m = new Mutex(false, "Local\\UsageTracker.Proc." + Program.Fnv(Program.NormalizeDataDir(dir).ToLowerInvariant())))
            {
                bool got;
                try { got = m.WaitOne(5000); }
                catch (AbandonedMutexException) { got = true; }   // 잡은 채 끝난 프로세스가 있었다
                if (!got) throw new IOException("프로세스 기록을 정리하는 중입니다. 잠시 뒤 다시 시도해 주십시오.");
                try { action(); }
                finally { m.ReleaseMutex(); }
            }
        }

        /// <summary>
        /// 이 경로에서 실행된 프로그램의 기록을 지운다. 이름·경로는 목록에서 바로 지우고 번호만 남긴다 (다시 쓰지 않도록. 지운 번호의 줄은 아무도 읽지 않는다).
        /// 줄은 지금 이어 쓰는 파일(오늘·이번 달)에서만 지우고, 지난 파일의 줄은 번호를 적어 두어 정리 프로세스가 지운다(Purge):
        /// 몇 달 치 수백 MB를 여기서 고치면 그동안 사용 기록이 멈추고 통계 창은 응답이 없는 것으로 본다.
        /// </summary>
        public static void Delete(string dir, ICollection<string> paths, DateTime now)
        {
            string listFile = Path.Combine(dir, ProcFormat.ListFile);
            if (paths.Count == 0 || !File.Exists(listFile)) return;
            var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            Locked(dir, () =>
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var g in LoadList(dir)) if (!g.Deleted && set.Contains(g.Path)) ids.Add(g.Id.ToString());
                if (ids.Count > 0)
                {
                    // 도중에 꺼져도 줄이 남지 않게 지울 번호부터 적는다 (목록에서 지워진 번호만 지운다)
                    File.AppendAllText(ProcFormat.PurgeList(dir), string.Join("\r\n", ids) + "\r\n", AtomicFile.Utf8NoBom);
                    AtomicFile.RewriteLines(listFile, line =>
                    {
                        string id = line.Split('\t')[0];
                        return ids.Contains(id) && line.Length > id.Length ? id : line;
                    });
                    foreach (var f in new[] { ProcFormat.DayFile(dir, now), ProcFormat.SumFile(dir, now) })
                        if (File.Exists(f)) AtomicFile.RewriteLines(f, line => WithoutIds(line, ids));
                }
                string sigs = Path.Combine(dir, ProcFormat.SigFile);
                if (File.Exists(sigs)) AtomicFile.RewriteLines(sigs, line => set.Contains(line.Split('\t')[0]) ? null : line);
            });
        }

        /// <summary>지난 파일에 지운 앱의 줄이 남아 있는지 (정리 프로세스를 띄워야 하는지).</summary>
        public static bool PurgePending(string dir) { return File.Exists(ProcFormat.PurgeList(dir)); }

        /// <summary>지울 번호의 줄이면 null, 부모만 지울 번호면 부모를 d로 바꾼 줄, 아니면 그대로. 번호는 M·S·E·H·A·R 줄 모두 셋째 칸이다.</summary>
        public static string WithoutIds(string line, HashSet<string> ids)
        {
            if (line.Length < 2 || line[1] != '\t' || "MSEHAR".IndexOf(line[0]) < 0) return line;
            var p = line.Split('\t');
            if (p.Length < 4) return line;
            if (ids.Contains(p[2])) return null;
            int parent = p[0] == "S" ? 4 : p[0] == "R" ? 3 : -1;
            if (parent < 0 || p.Length <= parent || !ids.Contains(p[parent])) return line;
            p[parent] = ProcFormat.Parent(ProcFormat.ParentDeleted);
            return string.Join("\t", p);
        }

        /// <summary>프로세스 기록 파일을 모두 지운다.</summary>
        public static void Reset(string dir)
        {
            if (Directory.GetFiles(dir, ProcFormat.AllFiles).Length == 0) return;
            Locked(dir, () => { foreach (var f in Directory.GetFiles(dir, ProcFormat.AllFiles)) File.Delete(f); });
        }
    }
}

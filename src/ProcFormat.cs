using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace UsageTracker
{
    /// <summary>
    /// 프로세스 기록(설정에서 켰을 때만 남는다)의 파일 형식. 쓰는 쪽(ProcWriter)·읽는 쪽(ProcDay)·삭제(ProcFiles)·정리(ProcCleaner)가
    /// 같은 규칙을 쓰도록 한곳에 둔다. 첫 줄은 "V 1", 칸은 탭으로 나눈다. 프로그램은 경로 대신 번호로 적고, 번호의 이름·경로는 목록에 한 번만 적는다.
    ///   proc-YYYY-MM-DD.tsv (하루 파일. 보관 기간이 지나면 지운다)
    ///     B  시각                                            여기서부터 다시 적는다 (시작·자정·일시정지 해제). 돌고 있는 프로세스의 S 줄이 모두 뒤따르므로,
    ///                                                        다시 적히지 않은 프로세스는 그사이 끝난 것이다. 창 유무도 "창 없음"부터 다시 적는다
    ///     M  시각  번호  CPU%  RAM(MB)  창(0·1)  빈칸          1분 동안의 프로그램 하나. CPU%는 코어 하나 기준. 빈칸은 프로그램별 GPU 자리
    ///     T  시각  CPU%  GPU%  GPU영상%  입력없는초  코어수  일시정지(0·1)    1분 동안의 PC 전체. CPU%는 모든 코어 기준, 못 읽은 값은 빈칸
    ///     S  시작  번호  PID  부모                          프로세스 시작. 부모는 번호 또는 빈칸(모름)·x(제외한 앱)·d(지운 앱)
    ///     E  끝    번호  PID  시작  CPU초                   프로세스 끝. 못 잰 CPU는 빈칸
    ///   proc-sum-YYYY-MM.tsv (1시간 요약. 계속 보관)
    ///     C  일시(ddHH)  첫분  끝분                          아래 H 줄들이 그 시간의 몇 분부터 몇 분까지를 담았는지
    ///     H  일시  번호  CPU초  CPU최고%  RAM평균  RAM최고  창없는동안CPU초  돈분  창있던분  코어수
    ///   proc-idle-YYYY-MM.tsv (자리 비움 중의 값. 정리 프로세스만 쓴다. 계속 보관)
    ///     D  날짜(dd)                                        이 날의 계산이 끝남
    ///     A  일시  번호  CPU초  창없는동안CPU초  돈분
    ///     R  날짜  번호  부모  횟수                          하루 동안의 실행 횟수
    ///     T  일시  CPU%  GPU%  GPU영상%  분  (자리 비움 중) CPU%  GPU%  GPU영상%  분
    ///   proc-list.tsv: 번호  이름  경로  처음본시각  처음(1 = 기능을 켰을 때 이미 돌고 있었음). 번호만 있는 줄은 지운 번호로, 다시 쓰지 않는다
    ///   proc-purge.tsv: 지난 파일에서 아직 줄을 지우지 않은 지운 번호 (정리 프로세스가 지우고 나면 없앤다)
    /// B·M·T의 시각은 HHmm, S·E의 시각은 HHmmss (파일 날짜와 다른 날이면 yyyyMMddHHmmss).
    /// </summary>
    static class ProcFormat
    {
        public const string ListFile = "proc-list.tsv", SigFile = "proc-sigs.tsv", PurgeFile = "proc-purge.tsv", AllFiles = "proc-*.tsv";
        public const string DayPrefix = "proc-", SumPrefix = "proc-sum-", IdlePrefix = "proc-idle-";

        /// <summary>목록의 경로 칸에 적는 값: 실행 파일이 없는 Windows 커널 프로세스 묶음.</summary>
        public const string KernelPath = ":kernel", KernelName = "Windows 커널";

        /// <summary>부모 칸의 뜻 (번호는 1부터).</summary>
        public const int ParentUnknown = 0, ParentExcluded = -1, ParentDeleted = -2;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string DayFile(string dir, DateTime day) { return Path.Combine(dir, DayPrefix + day.ToString("yyyy-MM-dd", Inv) + ".tsv"); }
        public static string PurgeList(string dir) { return Path.Combine(dir, PurgeFile); }
        public static string SumFile(string dir, DateTime day) { return Path.Combine(dir, SumPrefix + day.ToString("yyyy-MM", Inv) + ".tsv"); }
        public static string IdleFile(string dir, DateTime day) { return Path.Combine(dir, IdlePrefix + day.ToString("yyyy-MM", Inv) + ".tsv"); }

        /// <summary>하루 파일들 (날짜순).</summary>
        public static List<DateTime> Days(string dir)
        {
            var list = new List<DateTime>();
            if (!Directory.Exists(dir)) return list;
            foreach (var f in Directory.GetFiles(dir, AllFiles))
            {
                DateTime d;
                string n = Path.GetFileNameWithoutExtension(f);
                if (n.Length == 15 && DateTime.TryParseExact(n.Substring(5), "yyyy-MM-dd", Inv, DateTimeStyles.None, out d)) list.Add(d);
            }
            list.Sort();
            return list;
        }

        // ---------- 쓰기 ----------

        public static string Num(double v) { return double.IsNaN(v) ? "" : v.ToString("0.#", Inv); }
        public static string Num2(double v) { return double.IsNaN(v) ? "" : v.ToString("0.##", Inv); }
        public static string Minute(DateTime t) { return t.ToString("HHmm", Inv); }
        public static string Hour(DateTime t) { return t.ToString("ddHH", Inv); }

        /// <summary>프로세스가 시작하거나 끝난 시각. 파일 날짜(day)와 다른 날이면 날짜까지 적는다.</summary>
        public static string Time(DateTime t, DateTime day) { return t.ToString(t.Date == day.Date ? "HHmmss" : "yyyyMMddHHmmss", Inv); }

        public static string Parent(int id) { return id > 0 ? id.ToString(Inv) : id == ParentExcluded ? "x" : id == ParentDeleted ? "d" : ""; }

        // ---------- 읽기 ----------

        public static bool TryNum(string s, out double v)
        {
            v = double.NaN;
            return s.Length == 0 || double.TryParse(s, NumberStyles.Float, Inv, out v);
        }

        public static bool TryInt(string s, out int v) { return int.TryParse(s, NumberStyles.AllowLeadingSign, Inv, out v); }

        /// <summary>HHmm → 그날의 몇 번째 분인지.</summary>
        public static bool TryMinute(string s, out int minute)
        {
            int v;
            minute = 0;
            if (s.Length != 4 || !TryInt(s, out v) || v < 0 || v / 100 > 23 || v % 100 > 59) return false;
            minute = v / 100 * 60 + v % 100;
            return true;
        }

        /// <summary>ddHH → 그달 1일(month) 기준의 시각.</summary>
        public static bool TryHour(string s, DateTime month, out DateTime hour)
        {
            int v;
            hour = default(DateTime);
            if (s.Length != 4 || !TryInt(s, out v) || v / 100 < 1 || v / 100 > DateTime.DaysInMonth(month.Year, month.Month) || v % 100 > 23) return false;
            hour = new DateTime(month.Year, month.Month, v / 100, v % 100, 0, 0);
            return true;
        }

        public static bool TryTime(string s, DateTime day, out DateTime t)
        {
            t = default(DateTime);
            if (s.Length == 14) return DateTime.TryParseExact(s, "yyyyMMddHHmmss", Inv, DateTimeStyles.None, out t);
            TimeSpan v;
            if (s.Length != 6 || !TimeSpan.TryParseExact(s, "hhmmss", Inv, out v)) return false;
            t = day.Date + v;
            return true;
        }

        public static bool TryParent(string s, out int id)
        {
            if (s.Length == 0) { id = ParentUnknown; return true; }
            if (s == "x") { id = ParentExcluded; return true; }
            if (s == "d") { id = ParentDeleted; return true; }
            return TryInt(s, out id) && id > 0;
        }
    }
}

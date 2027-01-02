using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace UsageTracker
{
    /// <summary>
    /// --selftest: 가짜 환경(FakeEnv)으로 Tracker를 돌리고, 파일에 쓴 결과를 UsageReader로 다시 읽어 확인한다.
    /// 실제 창·입력·소리는 쓰지 않는다. 실패 수를 종료 코드로 돌려준다.
    /// </summary>
    static partial class SelfTest
    {
        sealed class FakeEnv : IEnv
        {
            public DateTime Base;
            public double T;                 // Base 이후 경과 초 (단조 시계)
            public double WallOffset;        // 벽시계만 바꿀 때 (시각 변경 시험)
            public double LastInputT;
            public string Fg = "a.exe";
            public bool Full;
            public HashSet<string> Audio = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Visible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly List<AppInfo> none = new List<AppInfo>();

            public long Ts() { return (long)(T * Stopwatch.Frequency); }
            public DateTime Now() { return Base.AddSeconds(T + WallOffset); }
            public uint IdleMs() { return (uint)Math.Max(0, (T - LastInputT) * 1000); }
            public IntPtr FgHwnd = (IntPtr)1;    // 지금 맨 앞 창 (창 바뀜 알림 지연 시험)
            public Dictionary<IntPtr, string> Windows = new Dictionary<IntPtr, string>();   // 창별 앱 (없으면 Fg)
            public IntPtr Foreground() { return FgHwnd; }
            public int Resolves;             // 맨 앞 창의 앱을 확인한 횟수 (실제로는 이때 앱 이름·경로가 appinfo.tsv에 남는다)
            public string AppOf(IntPtr hwnd) { Resolves++; string id; return Windows.TryGetValue(hwnd, out id) ? id : Fg; }
            public bool IsFullscreen(IntPtr hwnd) { return Full; }
            public HashSet<string> AudioApps() { return new HashSet<string>(Audio, StringComparer.OrdinalIgnoreCase); }
            public HashSet<string> VisibleApps() { return new HashSet<string>(Visible, StringComparer.OrdinalIgnoreCase); }
            public string Watched;           // 다른 모니터에 보이는 창으로 소리를 내는 앱 (시청 시험)
            public string WatchedAbove;      // Watched보다 위에 있는, 소리를 내는 다른 창
            public string WatchedApp(IntPtr fg, HashSet<string> audio) { return Array.Find(new[] { WatchedAbove, Watched }, id => id != null && audio.Contains(id)); }
            public string NameOf(string id) { return id; }
            public Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string PathOf(string id) { string p; return Paths.TryGetValue(id, out p) ? p : null; }
            public List<AppInfo> NewApps { get { return none; } }
            public void ResetApps() { }
            public void ForgetAudio(IEnumerable<string> ids) { }

            public void At(double t) { T = t; LastInputT = t; }   // 그 시각에 입력이 있었다
        }

        static readonly StringBuilder report = new StringBuilder();
        static int failures, checks;
        static string root;

        /// <summary>자체 시험 전체, 또는 seedsArg("--seeds=5001-6000")를 주면 그 시드의 무작위 사용만 (tools\selftest.ps1 -Seeds).</summary>
        public static int Run(string reportPath, string seedsArg = null)
        {
            root = Path.Combine(Path.GetTempPath(), "UsageTracker-selftest-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(root);
            System.Windows.Forms.Application.EnableVisualStyles();      // 통계 창처럼 맨 먼저: 컨트롤을 만든 뒤에 부르면 WinForms가 배율이 바뀌는 메시지를 처리하지 않는다
            var tests = new Dictionary<string, Action>
            {
                { "T01 기본 전환: 활성·사용·켜짐, 실행 ≥ 활성", T01_Basic },
                { "T02 자정 넘김 분할", T02_Midnight },
                { "T03 자리 비움: 마지막 입력 시점까지, 복귀", T03_Idle },
                { "T04 자리 비움 예외: 소리 재생", T04_IdleAudio },
                { "T05 자리 비움 예외: 전체 화면", T05_IdleFullscreen },
                { "T06 일시정지", T06_Pause },
                { "T07 잠금", T07_Lock },
                { "T08 절전", T08_Suspend },
                { "T09 시스템 시각 변경", T09_TimeChange },
                { "T10 비정상 종료 복구", T10_Recover },
                { "T11 타이머 공백 감지", T11_Gap },
                { "T12 열린 구간 읽기 (기록 중)", T12_OpenWhileAlive },
                { "T13 묶음 실행 시간 합집합, 시간대별 분할", T13_UnionHourly },
                { "T14 이름·숨김·합치기·해제 저장", T14_Catalog },
                { "T15 실행 시간에서 탐색기·바탕화면 제외", T15_ExcludeRunning },
                { "T16 앱 기록 삭제 (기록 중)", T16_DeleteApps },
                { "T17 전체 기록 초기화 (기록 중)", T17_ResetAll },
                { "T18 기록 모드 없이 삭제", T18_DeleteOffline },
                { "T19 실행기 exe 실행 대상 구분 (java·python·node·mmc)", T19_HostTargets },
                { "T20 다른 프로세스 명령줄 읽기", T20_CommandLine },
                { "T21 소리 판정 기억 (잠깐의 정적)", T21_AudioMemory },
                { "T22 날짜별 활성 시간", T22_Daily },
                { "T23 시작 메뉴 바로가기 만들기·유지", T23_Shortcut },
                { "T24 읽기 캐시: 파일이 바뀌면 다시 읽음", T24_ReaderCache },
                { "T25 즐겨찾기 저장·이전 형식 읽기", T25_Favorites },
                { "T26 터미널 안 CLI 도구 고르기", T26_CliPick },
                { "T27 npm CLI 패키지 이름", T27_NodePackage },
                { "T28 창 있는 앱은 CLI로 또 세지 않음", T28_CliExcludeWindowed },
                { "T29 CLI 마지막 실행 시각", T29_LastRun },
                { "T30 통계 창 상태 저장·불러오기", T30_UiPrefs },
                { "T31 자리 비움 예외 종료 후 시청 시간 보존", T31_IdleAfterAudio },
                { "T32 자정·월말 분할 시 0초 구간 미기록", T32_MidnightNoZeroLine },
                { "T33 실행기 특수문자·옵션·TSV 정제", T33_HostEdgeAndClean },
                { "T34 마지막 사용 정확도·장기 미실행 복구", T34_LastUsedAndLongGapRecover },
                { "T35 UWP 지연 인식·보조 모니터 최대화 판정", T35_UwpRetryAndFullscreen },
                { "T36 IPC 서명 검증·절전 중복 방지", T36_IpcAndSuspend },
                { "T37 저장 중간 실패 후 재시도 시 중복 없음", T37_FlushPartialFailure },
                { "T38 기록 제외 앱", T38_Exclude },
                { "T39 보조 모니터 시청", T39_WatchOtherMonitor },
                { "T40 오늘 사용 시간 (트레이 툴팁)", T40_TodayUsed },
                { "T41 업데이트 알림 판단", T41_UpdateDecision },
                { "T42 업데이트 URL·버전 검증 및 정식 우선", T42_UpdateSafety },
                { "T43 예외 뒤 보조 모니터 시청·일시정지 해제", T43_WatchAfterExceptionAndPause },
                { "T44 게임패드 순환 만료·툴팁 시간 형식", T44_GamepadAndTooltip },
                { "T45 보조 모니터 시청 일시정지·자정 경계 하한", T45_WatchBoundaryFloor },
                { "T46 업데이트 교체 복구·오류 링크 테마 색", T46_ReplaceRollbackAndTheme },
                { "T47 앱 카드: 전체·최근 기간 시간, 사용한 날·최장 연속", T47_AppCard },
                { "T48 늦은 창 바뀜 알림: 지금 맨 앞 창 다시 확인", T48_StaleForeground },
                { "T49 체크 상자 너비·자정 시각 표기·기준 팔레트·첫 기록 캐시", T49_UiPolishAndCheckBox },
                { "T50 맨 앞 창 다시 확인 기한·제외 앱·주기 확인", T50_ForegroundPollWindow },
                { "T51 일시정지 기한 주기 재개·작은 시각 보정 무시·화면 꺼짐", T51_PauseClockDisplay },
                { "T52 업데이트 서명·설정 보존·미래 파일 복구·오류 로그 돌리기", T52_SignatureAndFiles },
                { "T53 창 전환 누락 복구·느린 UWP 재판별·툴팁 잔류 방지", T53_ForegroundRecoveryAndPrivacy },
                { "T54 월말 자정 직후 마지막 사용", T54_MonthBoundaryLastUsed },
                { "T55 앱 통계 1회 집계·비일 타임라인 생략·프로세스 스냅숏 폴백", T55_PerfStatsAndSnapshot },
                { "T56 과거 달 미복구 O 상한·시각변경 공백·타임라인 상태·기간/색·목록 행 높이", T56_AuditRegressions },
                { "T57 파일별 복구 상한·64비트 IPC·월말 저장 분할·복구 오류수·타임라인 드래그/모서리", T57_RecoverIpcFlushErrorAndTimeline },
                { "T58 타임라인 휠 확대·20단계 초과 반복 후 되돌리기 홈 복귀", T58_TimelineZoomUndoHome },
                { "T59 연·주 보기 열린 구간·DST/시계 회귀 복구·모던 스탠바이 공백·일시정지 격리·인자/업데이트 상태", T59_HighAuditRegressions },
                { "T60 설치 정보(설치 위치 비교·제거 명령 경로)", T60_InstallInfo },
                { "T61 오디오 기억 초기화·공유 읽기 중 원자 교체·막대 클릭·로캘 무관 시각 표기", T61_Pre100Polish },
                { "T62 같은 exe 이름의 다른 앱 기록 (앱 ID 충돌)", T62_AppIdCollision },
                { "T63 입력 없는 창 바뀜의 활성 보류·자리 비움 되감기, 옛 실행 파일 앱 ID", T63_HeldActiveOnSwitchWithoutInput },
                { "T64 절전 알림 없이 자고 깬 직후: 주기 작업보다 먼저 온 입력 확인·설정 저장", T64_MissedSleepBeforeTick },
                { "T65 보조 모니터 시청 시작이 앞 앱의 활성과 겹치지 않음", T65_WatchStartNoOverlap },
                { "T66 일시정지·잠금 중에는 맨 앞 앱을 확인하지 않음", T66_NoResolveWhilePaused },
                { "T67 기록 파일이 잠긴 채 시작해도 옛 구간이 늘어나지 않음", T67_StartWithLockedFile },
                { "T68 메시지 없이 바뀐 시각·시간대를 주기 작업에서 반영", T68_ClockAndTimeZone },
                { "T69 버전 정보 없는 exe의 이름", T69_NameWithoutExe },
                { "T70 쓰던 중 전원이 꺼져 끝줄이 깨진 기록 파일", T70_TornLastLine },
                { "T71 무작위 사용: 겹침·잔 시간·닫히지 않은 구간 없음", T71_RandomUsage },
                { "T72 시청 중 조용한 장면·잠깐 앞에 뜬 창 뒤에도 이어짐", T72_WatchSurvivesShortBreak },
                { "T73 작업 표시줄이 맨 앞일 때 시청, 위에 있는 기록 제외 앱 창은 건너뜀", T73_WatchWithoutFrontApp },
                { "T74 아이콘 저장 파일: 다음부터 exe를 열지 않음, 바뀐 exe·깨진 파일은 다시 꺼냄", T74_IconStore },
                { "T75 앱 색을 처음 정할 때 아이콘을 동시에 꺼내도 색은 같음", T75_ColorsInParallel },
                { "T76 기록 줄을 나누지 않고 읽어도 판정이 같음", T76_FastLineReading },
                { "T77 앱 이름의 & 표시, 저장 실패 안내", T77_AmpersandAndSaveFailure },
                { "T78 프로세스 1분 기록: 기준, 같은 경로 합치기, 창 유무", T78_ProcMinutes },
                { "T79 프로세스 시작·끝: 부모, 짧은 프로세스, 번호 다시 쓰기, 핸들 수", T79_ProcRuns },
                { "T80 프로세스 기록의 자정과 다시 시작", T80_ProcMidnightAndRestart },
                { "T81 프로세스 기록의 일시정지·절전", T81_ProcPauseSleep },
                { "T82 프로세스 1시간 요약과 빠진 시간 채우기", T82_ProcHours },
                { "T83 PC 전체 CPU·GPU·GPU 영상", T83_ProcTotals },
                { "T84 프로세스 기록의 기록 제외 앱은 경로로", T84_ProcExclude },
                { "T85 프로세스 기록 삭제·전체 초기화", T85_ProcDelete },
                { "T86 프로세스 기록 정리: 자리 비움 중 값, 보관 기간", T86_ProcClean },
                { "T87 실제 프로세스·GPU 읽기", T87_ProcRealSource },
                { "T88 무작위 프로세스: 실제로 일어난 일과 같음", T88_ProcRandom },
                { "T89 서명 확인, 프로세스 탭의 숫자 표기와 지금 상태", T89_ProcView },
                { "T90 화면 배율을 따라감", T90_Scaling },
                { "T91 통계 창을 배율이 다른 모니터로 옮기기, 저장한 창 크기", T91_WindowScaling },
            };
            if (seedsArg != null)
            {
                string range = seedsArg.Substring(8);
                tests = new Dictionary<string, Action> { { "무작위 사용, 시드 " + range, () => RandomRange(range) }, { "무작위 프로세스, 시드 " + range, () => ProcRandomRange(range) } };
            }
            foreach (var kv in tests)
            {
                int before = failures;
                try { kv.Value(); }
                catch (Exception ex) { Fail("예외: " + ex); }
                report.Insert(report.Length, (failures == before ? "[통과] " : "[실패] ") + kv.Key + "\r\n");
                FlushPending();
            }
            report.Append("\r\n").Append(checks).Append("개 확인, 실패 ").Append(failures).Append("개\r\n");
            File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(true));
            try { Directory.Delete(root, true); } catch { }
            return failures;
        }

        /// <summary>
        /// --bench: 1년치 가상 기록(하루 활성 전환 400회, 실행 앱 12개)을 만들어 기간별 읽기·집계 시간을 잰다.
        /// </summary>
        public static void Bench(string reportPath)
        {
            string dir = Path.Combine(Path.GetTempPath(), "UsageTracker-bench-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            try
            {
                var rnd = new Random(1);
                var w = new SessionWriter(dir);
                var end = new DateTime(2026, 12, 31);
                var start = end.AddDays(-365);
                long lines = 0;
                for (var day = start; day < end; day = day.AddDays(1))
                {
                    var t = day.AddHours(9);
                    var dayEnd = day.AddHours(23);
                    w.AddClosed(new Segment { Kind = 'P', AppId = "-", Start = t }, dayEnd);
                    w.AddClosed(new Segment { Kind = 'U', AppId = "-", Start = t }, dayEnd);
                    for (int r = 0; r < 12; r++)
                        w.AddClosed(new Segment { Kind = 'R', AppId = "app" + r + ".exe", Start = t.AddMinutes(r) }, dayEnd);
                    lines += 14;
                    for (int i = 0; i < 400 && t < dayEnd; i++)
                    {
                        var e = t.AddSeconds(30 + rnd.Next(170));
                        w.AddClosed(new Segment { Kind = 'A', AppId = "app" + rnd.Next(20) + ".exe", Start = t }, e);
                        t = e; lines++;
                    }
                    if (day.Day == 1 || day.AddDays(1) == end) w.Flush(day, new Segment[0]);
                }
                w.Flush(end, new Segment[0]);
                long bytes = 0;
                foreach (var f in Directory.GetFiles(dir, "sessions-*.tsv")) bytes += new FileInfo(f).Length;
                sb.AppendFormat("가상 기록: {0:N0}줄, {1:N1}MB\r\n", lines, bytes / 1048576.0);

                var ranges = new[] { Tuple.Create("일", end.AddDays(-1)), Tuple.Create("주", end.AddDays(-7)),
                                     Tuple.Create("월", end.AddMonths(-1)), Tuple.Create("년", end.AddDays(-365)) };
                foreach (var r in ranges)
                {
                    bool isDay = r.Item1 == "일";
                    var sw = Stopwatch.StartNew();
                    var segs = UsageReader.Read(dir, r.Item2, end, end.AddDays(1), false);
                    var sum = UsageReader.Summarize(segs, id => id, r.Item2, end, isDay);
                    sw.Stop();
                    var sw2 = Stopwatch.StartNew();   // 두 번째: 해석 캐시 사용 (화면 갱신 상황)
                    segs = UsageReader.Read(dir, r.Item2, end, end.AddDays(1), false);
                    UsageReader.Summarize(segs, id => id, r.Item2, end, isDay);
                    sw2.Stop();
                    sb.AppendFormat("{0}: 처음 {1:N0}ms, 다시 {2:N0}ms (구간 {3:N0}개, 앱 {4}개)\r\n",
                        r.Item1, sw.ElapsedMilliseconds, sw2.ElapsedMilliseconds, segs.Count, sum.Active.Count);
                }
                sb.AppendFormat("최대 메모리(GC 힙): {0:N1}MB\r\n", GC.GetTotalMemory(false) / 1048576.0);
            }
            finally
            {
                File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(true));
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // 실패 메시지는 시험 이름 아래에 붙이도록 모아 둔다
        static readonly StringBuilder pending = new StringBuilder();
        static void FlushPending() { report.Append(pending); pending.Clear(); }
        static void Fail(string msg) { failures++; pending.Append("    - ").Append(msg).Append("\r\n"); }

        static void Near(string what, double expected, double actual, double tol = 1.0)
        {
            checks++;
            if (Math.Abs(expected - actual) > tol) Fail(what + ": 기대 " + expected + ", 실제 " + actual.ToString("0.##"));
        }

        static void True(string what, bool cond)
        {
            checks++;
            if (!cond) Fail(what);
        }

        // ---------- 도우미 ----------

        static string NewDir()
        {
            string d = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        static Tracker NewTracker(FakeEnv env, string dir)
        {
            var t = new Tracker(env, new SessionWriter(dir));
            t.IdleThresholdMs = 300 * 1000;
            t.TickIntervalMs = 60 * 1000;
            t.Start();
            return t;
        }

        static FakeEnv NewEnv(int hour = 10, int minute = 0)
        {
            return new FakeEnv { Base = new DateTime(2026, 3, 10, hour, minute, 0) };
        }

        static UsageSummary Sum(string dir, DateTime day, int days = 1)
        {
            var segs = UsageReader.Read(dir, day.Date, day.Date.AddDays(days), day.Date.AddDays(days + 1), false);
            return UsageReader.Summarize(segs, id => id, day.Date, day.Date.AddDays(days));
        }

        /// <summary>앱(들)의 [from, to) 활성(kind='A') 또는 실행(kind='R') 시간(초). 겹치는 구간은 한 번만 센다.</summary>
        static double AppSeconds(string dir, ICollection<string> ids, char kind, DateTime from, DateTime to, DateTime now, bool recorderAlive)
        {
            return UsageReader.UnionSeconds(UsageReader.Read(dir, from, to, now, recorderAlive, new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase).Contains, kind));
        }

        static double Get(Dictionary<string, double> d, string k) { double v; return d.TryGetValue(k, out v) ? v : 0; }

        /// <summary>실제처럼 60초마다 주기 작업을 돌리며 until까지 시간을 보낸다 (입력 없음).</summary>
        static void TicksTo(FakeEnv env, Tracker t, double until)
        {
            double next = Math.Floor(env.T / 60) * 60 + 60;
            while (next <= until) { env.T = next; t.Tick(); next += 60; }
            env.T = until;
        }
    }
}

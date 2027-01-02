using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace UsageTracker
{
    /// <summary>
    /// 기록 모드의 핵심 상태 기계. 열린 구간을 상태에 맞게 열고 닫는다.
    ///   활성(A): 잠금·절전·일시정지·자리 비움이 아니고 맨 앞 앱이 있을 때
    ///   실행(R): 잠금·절전·일시정지가 아닐 때 (자리 비움 중에도 계속)
    ///   PC 사용(U): 잠금·절전·자리 비움이 아닐 때 (일시정지와 무관)
    ///   PC 켜짐(P): 절전이 아닐 때
    /// 바깥 세계는 IEnv로만 본다 (자체 시험에서 가짜로 바꿔 끼움).
    /// </summary>
    sealed class Tracker
    {
        readonly IEnv env;
        readonly SessionWriter writer;
        ProcMonitor proc;             // 프로세스 기록 (설정에서 켰을 때만. 꺼져 있으면 null)
        int procErrors;

        Segment active, used, on;
        readonly Dictionary<string, Segment> running = new Dictionary<string, Segment>(StringComparer.OrdinalIgnoreCase);

        IntPtr fgHwnd;
        string fgApp;
        bool fgExcluded;              // 맨 앞 앱이 기록 제외 앱이라 fgApp이 비어 있음 (다시 확인할 필요 없음)
        long fgPollUntilTs = long.MinValue;   // 앱이 잡히지 않는 맨 앞 창을 짧게 다시 확인하는 기한
        string lastActiveApp;
        bool sessionLocked, displayOff, suspended, idle, paused, started, recoverPending = true;
        DateTime pauseUntil;          // DateTime.MaxValue = 다시 켤 때까지
        long lastTickTs;
        long lastAliveTs;             // 마지막으로 PC가 깨어 있음이 확인된 단조 시각 (주기·이벤트 공통, 절전 누락 공백 판정용)
        DateTime lastTickWall;        // lastTickTs와 같은 순간의 벽시계 (시각 변경 폭 계산용)
        long lastExceptionTs = long.MinValue;   // 소리·전체 화면 예외가 마지막으로 확인된 시점
        long activeFloorTs = long.MinValue;     // 보조 모니터 시청 되감기 하한 (시작·잠금·절전·일시정지·시각 변경·자정 경계, 앞 앱의 활성이 끝난 때)
        string watchApp;              // 입력은 없지만 다른 모니터에서 보고 있는 앱 (소리 + 보이는 창). 있으면 활성 시간을 이 앱에
        HashSet<string> excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 기록하지 않을 앱 ID
        DateTime usedDay; double usedTodayClosed;   // 트레이 툴팁용: 오늘 닫힌 PC 사용(U) 시간 합계

        // 입력 없이 맨 앞 창이 바뀌어(알림 창이 앞으로 오는 등) 닫힌 활성 구간에서 마지막 입력 뒤의 부분. 바로 쓰면 뒤이어
        // 자리 비움이 됐을 때 되감지 못하므로, 입력이 돌아오면 그대로 쓰고 자리 비움이 되면 버린다. 파일에는 아직 아무 줄도 없다.
        sealed class Held { public Segment Seg; public long EndTs; }
        readonly List<Held> held = new List<Held>();

        /// <summary>마지막 입력 뒤 이만큼 지난 뒤의 창 바뀜에서만 활성 구간을 보류한다 (그보다 짧은 차이는 무시할 만하다).</summary>
        public const int HoldWithoutInputMs = 30 * 1000;

        public int IdleThresholdMs = 5 * 60 * 1000;
        public int TickIntervalMs = 60 * 1000;

        /// <summary>창 바뀜 뒤 앱이 잡히지 않을 때 맨 앞 창을 다시 확인하는 시간. 그 뒤로는 주기 작업에서만 확인한다.</summary>
        public const int ForegroundPollWindowMs = 10 * 1000;

        /// <summary>이보다 작은 시각 변경(인터넷 시간 동기화 등)은 구간을 나누지 않는다.</summary>
        public const int TimeChangeToleranceMs = 2000;

        bool locked { get { return sessionLocked || displayOff; } }

        public Tracker(IEnv env, SessionWriter writer)
        {
            this.env = env;
            this.writer = writer;
        }

        public bool IsIdle { get { return idle; } }
        public bool IsPaused { get { return paused; } }
        public DateTime PauseUntil { get { return pauseUntil; } }
        public bool IsLocked { get { return locked; } }
        public bool HasActiveApp { get { return fgApp != null; } }
        /// <summary>지금 맨 앞 창이 전체 화면인지 (게임·영상 중에는 업데이트 안내를 띄우지 않으려고).</summary>
        public bool ForegroundFullscreen { get { return env.IsFullscreen(env.Foreground()); } }
        /// <summary>자리 비움 판정을 짧게 다시 봐야 하는 상태 (자리 비움, 또는 다른 모니터 시청 중).</summary>
        public bool NeedsIdlePoll { get { return idle || watchApp != null; } }

        /// <summary>
        /// 맨 앞 창이 앱으로 잡히지 않아(작업 표시줄, 이미 닫힌 창 등) 활성 구간이 없는 동안, 창이 바뀐 뒤 잠깐(ForegroundPollWindowMs) true.
        /// 창 바뀜 알림이 늦게 오거나 빠지면 실제 앱이 맨 앞에 있어도 다음 알림까지 비어 있으므로 짧게 다시 확인한다.
        /// 기록 제외 앱이나 바탕 화면이 오래 맨 앞에 있어도 1초마다 깨어나지 않도록 기한을 두고, 그 뒤로는 주기 작업이 확인한다.
        /// </summary>
        public bool NeedsForegroundPoll
        {
            get { return started && fgApp == null && !fgExcluded && watchApp == null && ActiveAllowed && env.Ts() < fgPollUntilTs; }
        }

        /// <summary>
        /// 맨 앞 창이 바뀌었으면 반영한다 (같은 창이면 아무것도 하지 않음).
        /// retrySameWindow가 true면(내부 창이 늦게 뜨는 UWP 프레임) 같은 창도 다시 판별한다. 바뀌었으면 true.
        /// </summary>
        public bool PollForeground(bool retrySameWindow = false)
        {
            if (!NeedsForegroundPoll) return false;
            IntPtr h = env.Foreground();
            if (h == fgHwnd)
            {
                if (!retrySameWindow || fgHwnd == IntPtr.Zero) return false;
                bool ex;
                string resolved = Resolve(fgHwnd, out ex);
                if (resolved == null && !ex) return false;
                fgApp = resolved; fgExcluded = ex;
                fgPollUntilTs = long.MinValue;
                Reconcile();
                return true;
            }
            OnForeground(h);
            return true;
        }

        /// <summary>기록하지 않을 앱. 바꾸면 열린 구간을 바로 닫는다.</summary>
        public void SetExcluded(IEnumerable<string> ids)
        {
            excluded = new HashSet<string>(ids ?? new string[0], StringComparer.OrdinalIgnoreCase);
            WithProc(p => p.SetExcluded(ExcludedPaths()));
            if (watchApp != null && excluded.Contains(watchApp)) watchApp = null;
            if (lastActiveApp != null && excluded.Contains(lastActiveApp)) lastActiveApp = null;
            if (!started || suspended) return;
            Alive(env.Ts());
            RefreshForeground();
            Reconcile();
            RefreshRunning();
        }

        // ---------- 프로세스 기록 ----------

        /// <summary>프로세스 기록을 켜거나(monitor) 끈다(null). 일시정지·절전·저장·삭제는 이 클래스가 함께 전한다.</summary>
        public void UseProcMonitor(ProcMonitor monitor)
        {
            WithProc(p => { p.Stop(); p.Flush(); });
            proc = monitor;
            WithProc(p =>
            {
                p.TickIntervalMs = TickIntervalMs;
                p.SetPaused(paused);
                p.SetExcluded(ExcludedPaths());
                p.Start();
            });
        }

        /// <summary>10초마다: 새로 뜨고 끝난 프로세스.</summary>
        public void CheckProcesses()
        {
            if (!suspended) WithProc(p => p.Check());
        }

        HashSet<string> ExcludedPaths() { return ProcFiles.PathsOf(excluded, env.PathOf); }

        /// <summary>프로세스 기록에서 난 오류가 사용 시간 기록을 막지 않게 한다. 같은 오류가 10초마다 쌓이지 않도록 잇따른 오류는 세 번만 적는다.</summary>
        void WithProc(Action<ProcMonitor> action)
        {
            if (proc == null) return;
            try { action(proc); procErrors = 0; }
            catch (Exception ex) { if (procErrors++ < 3) ErrorLog.Write("proc", ex); }
        }

        string Resolve(IntPtr hwnd, out bool isExcluded)
        {
            string id = env.AppOf(hwnd);
            isExcluded = id != null && excluded.Contains(id);
            return isExcluded ? null : id;
        }

        /// <summary>
        /// 맨 앞 창을 정한다. 앱이 잡히지 않으면 잠깐 다시 확인하도록 기한을 연다.
        /// 일시정지·잠금·절전 중에는 어느 앱인지 알아보지 않는다 (알아보기만 해도 이름·경로가 appinfo.tsv에 남는다). 풀릴 때 다시 정한다.
        /// </summary>
        void SetForeground(IntPtr hwnd)
        {
            fgHwnd = hwnd;
            fgApp = null; fgExcluded = false; fgPollUntilTs = long.MinValue;
            if (!RunningAllowed) return;
            fgApp = Resolve(hwnd, out fgExcluded);
            if (fgApp == null && !fgExcluded) fgPollUntilTs = env.Ts() + Clock.MsToTs(ForegroundPollWindowMs);
        }

        /// <summary>오늘 PC 사용(U) 시간(초). 트레이 툴팁용.</summary>
        public double TodayUsedSeconds()
        {
            DateTime today = env.Now().Date;
            RollDay(today);
            double open = 0;
            if (used != null)
            {
                var from = used.Start < today ? today : used.Start;
                open = Math.Max(0, (env.Now() - from).TotalSeconds);
            }
            return usedTodayClosed + open;
        }

        /// <summary>날짜가 바뀌었으면 오늘 사용 시간 합계를 0부터 다시 센다.</summary>
        void RollDay(DateTime today)
        {
            if (usedDay != today) { usedDay = today; usedTodayClosed = 0; }
        }

        /// <summary>소리·전체 화면 예외와 다른 모니터 시청 상태를 지운다 (잠금·절전·자리 비움·전체 닫기 때).</summary>
        void ClearException()
        {
            lastExceptionTs = long.MinValue;
            watchApp = null;
        }

        /// <summary>시작할 때 이미 기록된 오늘 사용 시간을 넣어 둔다.</summary>
        public void SeedTodayUsed(DateTime day, double seconds)
        {
            usedDay = day.Date;
            usedTodayClosed = seconds;
        }

        public string StatusText()
        {
            if (suspended) return "절전";
            if (sessionLocked) return "잠금";
            if (displayOff) return "화면 꺼짐";
            if (paused) return pauseUntil == DateTime.MaxValue ? "일시정지 중" : "일시정지 중 (" + pauseUntil.ToString("HH:mm") + "까지)";
            if (idle) return "자리 비움";
            // 트레이를 누르면 맨 앞 창이 작업 표시줄로 바뀌므로, 마지막으로 기록한 앱을 보여 준다
            string id = active != null ? active.AppId : lastActiveApp;
            return id != null ? "기록 중: " + env.NameOf(id) : "기록 중";
        }

        bool ActiveAllowed { get { return !locked && !suspended && !paused && !idle; } }
        bool RunningAllowed { get { return !locked && !suspended && !paused; } }
        bool UsedAllowed { get { return !locked && !suspended && !idle; } }
        bool OnAllowed { get { return !suspended; } }

        // ---------- 시작·종료 ----------

        public void Start()
        {
            // 다른 프로그램이 기록 파일을 잡고 있어 실패해도 기록은 시작한다. 옛 구간은 다음 저장 때 닫는다
            try { RecoverPrevious(); } catch (Exception ex) { ErrorLog.Write("start", ex); }
            MarkTick();
            activeFloorTs = lastTickTs;
            started = true;
            OnForeground(env.Foreground());
            RefreshRunning();
        }

        /// <summary>
        /// 비정상 종료로 열린 채 남은 구간을 마지막 저장 시점에서 닫는다. 이번 실행의 저장 시각(F)을 쓰기 전에 해야 한다:
        /// 뒤에 F가 붙으면 옛 구간이 그 시각까지 이어진 것으로 읽힌다.
        /// </summary>
        void RecoverPrevious()
        {
            if (!recoverPending) return;
            int recovered = writer.Recover(env.Now());
            recoverPending = false;
            if (recovered > 0) ErrorLog.Write("recover", new Exception("비정상 종료로 열린 구간 " + recovered + "개를 마지막 저장 시점에서 닫음"));
        }

        public void Shutdown()
        {
            OnTimeChanged();   // 방금 바뀐 시각은 여기서 나눈다 (Flush에서 나누면 구간이 다시 열린다)
            CutMissedGap(env.Ts(), env.Now());
            CloseAll(env.Ts());
            WithProc(p => p.Stop());
            Flush();
        }

        // ---------- 이벤트 ----------

        public void OnForeground(IntPtr hwnd)
        {
            long ts = env.Ts();
            bool cut = Alive(ts);
            SettleHeld(ts);
            SetForeground(hwnd);
            Reconcile();
            if (cut) RefreshRunning();
        }

        /// <summary>세션 잠금·연결 끊김.</summary>
        public void SetLocked(bool value)
        {
            if (sessionLocked == value) return;
            Alive(env.Ts());
            bool was = locked;
            sessionLocked = value;
            if (locked != was) ApplyLock(locked);
        }

        /// <summary>
        /// 화면 꺼짐(모니터 전원·모던 스탠바이). 잠금과 같게 다룬다: 볼 수 없는 화면의 활성·실행·사용 시간은 세지 않고 PC 켜짐만 센다.
        /// 모던 스탠바이에서는 절전 알림(PBT_APMSUSPEND)이 오지 않아, 이것이 없으면 화면이 꺼진 뒤 앱이 멈출 때까지 실행 시간이 이어진다.
        /// </summary>
        public void SetDisplayOff(bool value)
        {
            if (displayOff == value) return;
            Alive(env.Ts());
            bool was = locked;
            displayOff = value;
            if (locked != was) ApplyLock(locked);
        }

        void ApplyLock(bool value)
        {
            CommitHeld();   // 잠금·화면 꺼짐은 PC 사용(U)도 그 시각에 끝나므로 보류분은 그대로 쓴다
            idle = false;
            ClearException();
            activeFloorTs = env.Ts();
            RefreshForeground();
            Reconcile();
            if (!value) RefreshRunning();
        }

        /// <summary>절전 상태 전환. 실제로 상태가 바뀌었을 때만 true.</summary>
        public bool SetSuspended(bool value)
        {
            if (suspended == value) return false;
            if (value) CutMissedGap(env.Ts(), env.Now());
            if (value) CommitHeld();
            suspended = value;
            idle = false;
            ClearException();
            if (value)
            {
                activeFloorTs = env.Ts();
                Reconcile();
                Flush();
            }
            else
            {
                MarkTick();
                activeFloorTs = lastTickTs;
                RefreshForeground();
                Reconcile();
                RefreshRunning();
                WithProc(p => p.Resume());
            }
            return true;
        }

        /// <summary>minutes &gt; 0: 그만큼 일시정지, minutes &lt; 0: 다시 켤 때까지, 0: 재개.</summary>
        public void SetPause(int minutes)
        {
            long ts = env.Ts();
            Alive(ts);
            CommitHeld();
            paused = minutes != 0;
            pauseUntil = minutes > 0 ? env.Now().AddMinutes(minutes) : DateTime.MaxValue;
            activeFloorTs = ts;
            ClearException();
            RefreshForeground();
            Reconcile();
            if (!paused) RefreshRunning();
            WithProc(p => p.SetPaused(paused));
        }

        /// <summary>
        /// 시스템 시각이 바뀌면 열린 구간을 모두 닫고 새 시각으로 다시 연다.
        /// 인터넷 시간 동기화처럼 작은 보정(TimeChangeToleranceMs 미만)은 구간을 나누지 않는다. 바뀌었으면 true.
        /// </summary>
        public bool OnTimeChanged()
        {
            long ts = env.Ts();
            DateTime expected = lastTickWall.AddSeconds((double)(ts - lastTickTs) / Stopwatch.Frequency);
            if (Math.Abs((env.Now() - expected).TotalMilliseconds) < TimeChangeToleranceMs) return false;
            // 절전 알림 누락 뒤 복귀 직후 WM_TIMECHANGE가 Tick()보다 먼저 와도 공백 이전 구간만 cut에서 자르고 복귀 후 구간은 보존한다
            if (HasMissedGap(ts)) CloseBefore(lastAliveTs + Clock.MsToTs(TickIntervalMs));
            CloseAll(ts);
            MarkTick();
            activeFloorTs = lastTickTs;
            Reconcile();
            RefreshRunning();
            return true;
        }

        bool HasMissedGap(long ts)
        {
            return started && !suspended && (ts - lastAliveTs) * 1000 / Stopwatch.Frequency > TickIntervalMs * 3L;
        }

        /// <summary>타이머가 오래 멈췄다면(절전 알림 누락·모던 스탠바이 등) 공백 이전 구간만 마지막 확인+1주기에서 끊는다.</summary>
        bool CutMissedGap(long ts, DateTime now)
        {
            if (!HasMissedGap(ts)) return false;
            CloseBefore(lastAliveTs + Clock.MsToTs(TickIntervalMs));
            lastAliveTs = lastTickTs = ts;
            lastTickWall = now;
            activeFloorTs = ts;
            return true;
        }

        /// <summary>이벤트가 왔으니 PC는 깨어 있다. 그 전에 절전 알림 없이 잔 공백이 있으면 먼저 끊는다 (끊었으면 true).</summary>
        bool Alive(long ts)
        {
            bool cut = CutMissedGap(ts, env.Now());
            lastAliveTs = ts;
            return cut;
        }

        void MarkTick()
        {
            lastAliveTs = lastTickTs = env.Ts();
            lastTickWall = env.Now();
        }

        void RefreshForeground()
        {
            SetForeground(env.Foreground());
        }

        // ---------- 주기 작업 (기본 1분) ----------

        public void Tick()
        {
            TickUsage();
            if (!suspended) WithProc(p => { p.SetExcluded(ExcludedPaths()); p.Minute(); });   // 잠금·일시정지 중에도. 업데이트로 바뀐 제외 앱의 경로는 여기서 따라간다
        }

        void TickUsage()
        {
            OnTimeChanged();   // 시간대 변경처럼 시각 변경 알림이 오지 않았을 수 있는 경우도 1분 안에 반영
            long ts = env.Ts();
            DateTime now = env.Now();

            // 타이머가 오래 멈췄다면(절전 알림 누락 등) 그 사이는 기록하지 않는다
            if (CutMissedGap(ts, now))
            {
                RefreshForeground();
                Reconcile();
            }
            else
            {
                lastAliveTs = lastTickTs = ts;
                lastTickWall = now;
            }

            SplitAtMidnight(now);
            SettleHeld(ts);

            if (suspended) return;

            // 일시정지 기한이 지났는데 타이머가 오지 않았으면(절전 등) 여기서 재개한다
            if (paused && pauseUntil != DateTime.MaxValue && now >= pauseUntil) SetPause(0);

            if (locked) return;
            if (paused)
            {
                // 일시정지 중에는 앱 메타데이터(appinfo.tsv) 수집·보조 모니터 시청 판정을 하지 않고 PC 사용(U) 자리 비움만 본다
                if (!idle)
                {
                    uint idleMs = env.IdleMs();
                    if (idleMs >= IdleThresholdMs) EnterIdle(ts, idleMs);
                }
                return;
            }

            if (ActiveAllowed)
            {
                IntPtr h = env.Foreground();
                if (h != fgHwnd) OnForeground(h);   // 알림 누락 보정(fgApp이 있어도 실제 맨 앞 창이 달라졌으면 반영)
                else if (fgApp == null && fgHwnd != IntPtr.Zero && !fgExcluded)
                {
                    // UWP 창이 막 뜰 때 안쪽 앱이 아직 없어 fgApp이 비어 있었을 수 있으므로 다시 확인한다
                    bool ex;
                    string resolved = Resolve(fgHwnd, out ex);
                    if (resolved != null || ex) { fgApp = resolved; fgExcluded = ex; fgPollUntilTs = long.MinValue; Reconcile(); }
                }
            }

            var audioApps = env.AudioApps();
            audioApps.ExceptWith(excluded);   // 기록 제외 앱의 창이 그 아래에서 보는 영상을 가로채지 않게

            // 자리 비움 판정: 입력이 없어도 맨 앞 앱이 소리를 내거나 전체 화면이면 사용 중으로 본다
            if (!idle && !locked)
            {
                uint idleMs = env.IdleMs();
                bool exception = fgApp != null && (audioApps.Contains(fgApp) || env.IsFullscreen(fgHwnd));
                if (exception) { lastExceptionTs = ts; SettleHeld(ts); SetWatch(null, ts, now); }
                else if (idleMs >= IdleThresholdMs)
                {
                    // 입력이 없어도 보이는 창으로 소리를 내는 앱이 있으면 그 앱을 보고 있는 것으로 본다
                    string watched = audioApps.Count == 0 ? null : env.WatchedApp(fgHwnd, audioApps);
                    if (watched != null)
                    {
                        // 시청은 마지막 입력 때부터로 보되, 예외 구간·현재 구간 시작·일시정지/잠금/절전/자정 경계 이전으로는 되감지 않는다
                        long at = ConfirmedTs(ts, idleMs);
                        if (active != null && at < active.StartTs) at = active.StartTs;
                        if (used != null && at < used.StartTs) at = used.StartTs;
                        if (activeFloorTs > at) at = Math.Min(activeFloorTs, ts);
                        lastExceptionTs = ts;
                        SettleHeld(ts);
                        if (watchApp == null) SetWatch(watched, at, now.AddSeconds(-(double)(ts - at) / Stopwatch.Frequency));
                        else SetWatch(watched, ts, now);
                    }
                    // 조용한 장면이나 잠깐 앞에 뜬 창일 수 있으므로 소리·전체 화면이 마지막으로 확인된 때부터도 기준 시간만큼 기다린다.
                    // 바로 자리 비움으로 보면 입력이 돌아올 때까지 남은 영상이 통째로 빠진다. 기다린 시간은 EnterIdle이 되감는다
                    else if (ts - ConfirmedTs(ts, idleMs) >= Clock.MsToTs(IdleThresholdMs)) { SetWatch(null, ts, now, false); EnterIdle(ts, idleMs); }
                }
                else SetWatch(null, ts, now);
            }

            SampleRunning(audioApps, ts, now);
        }

        /// <summary>자리 비움 중 짧은 간격으로 호출. 입력이 돌아오면 true.</summary>
        public bool IdlePoll()
        {
            if (!idle && watchApp == null) return true;
            uint idleMs = env.IdleMs();
            uint resumeLimit = IdleThresholdMs > 0 ? (uint)Math.Min(5000, IdleThresholdMs - 1) : 5000;
            if (idleMs > resumeLimit) return false;
            // 절전 알림 없이 자고 깼다면 깨운 입력을 주기 작업보다 여기서 먼저 본다: 잔 시간부터 끊는다
            long ts = env.Ts();
            bool cut = Alive(ts);
            // 입력 시점부터 다시 맨 앞 앱으로 (다른 모니터 시청 중이었으면 시청은 거기까지)
            idle = false;
            ClearException();
            RefreshForeground();
            ReconcileAt(ts - Clock.MsToTs(idleMs), env.Now().AddMilliseconds(-idleMs));
            if (cut) RefreshRunning();
            return true;
        }

        /// <summary>PC 앞에 있던 것이 마지막으로 확인된 시각: 마지막 입력, 또는 그 뒤에 소리·전체 화면 예외(영상 시청)가 있었으면 그때.</summary>
        long ConfirmedTs(long ts, uint idleMs)
        {
            return Math.Max(ts - Clock.MsToTs(idleMs), Math.Min(lastExceptionTs, ts));
        }

        void EnterIdle(long ts, uint idleMs)
        {
            idle = true;
            long at = ConfirmedTs(ts, idleMs);   // 그 뒤는 세지 않는다
            ClearException();
            CommitHeld(at);   // 입력 없이 창이 바뀌어 보류한 구간도 마지막 입력 시각까지만
            if (active != null) { Close(active, Math.Max(at, active.StartTs)); active = null; }
            if (used != null) { Close(used, Math.Max(at, used.StartTs)); used = null; }
        }

        /// <summary>잠금 해제·절전 복귀·일시정지 해제·시각 변경 직후 실행 시간을 바로 다시 연다 (다음 주기까지 기다리지 않음).</summary>
        void RefreshRunning()
        {
            if (!RunningAllowed) return;
            SampleRunning(env.AudioApps(), env.Ts(), env.Now());
        }

        /// <summary>실행 시간: 보이는 창이 있거나 소리를 내는 앱 + 지금 활성 앱.</summary>
        void SampleRunning(HashSet<string> audioApps, long ts, DateTime now)
        {
            if (!RunningAllowed) return;
            var set = env.VisibleApps();
            set.UnionWith(audioApps);
            set.RemoveWhere(id => !AppResolver.CountsAsRunning(id) || excluded.Contains(id));
            if (active != null && AppResolver.CountsAsRunning(active.AppId)) set.Add(active.AppId);

            var toClose = new List<string>();
            foreach (var kv in running) if (!set.Contains(kv.Key)) toClose.Add(kv.Key);
            foreach (var id in toClose) { Close(running[id], ts); running.Remove(id); }
            foreach (var id in set) EnsureRunning(id, ts, now);
        }

        void SplitAtMidnight(DateTime now)
        {
            if (on != null && on.Start.Date < now.Date) on = SplitSeg(on, now.Date);
            if (used != null && used.Start.Date < now.Date) used = SplitSeg(used, now.Date);
            if (active != null && active.Start.Date < now.Date) active = SplitSeg(active, now.Date);
            var keys = new List<string>(running.Keys);
            foreach (var k in keys)
                if (running[k].Start.Date < now.Date) running[k] = SplitSeg(running[k], now.Date);
        }

        Segment SplitSeg(Segment s, DateTime midnight)
        {
            long ts = Clock.TsAt(s, midnight);
            if (ts > activeFloorTs) activeFloorTs = ts;
            writer.AddClosed(s, midnight);
            return Segment.Open(s.Kind, s.AppId, midnight, ts);
        }

        // ---------- 구간 열고 닫기 ----------

        void Reconcile()
        {
            ReconcileAt(env.Ts(), env.Now());
        }

        void ReconcileAt(long ts, DateTime now)
        {
            Toggle(ref on, OnAllowed, 'P', ts, now);
            Toggle(ref used, UsedAllowed, 'U', ts, now);

            string want = ActiveAllowed ? (watchApp ?? fgApp) : null;
            if (active != null && !string.Equals(active.AppId, want, StringComparison.OrdinalIgnoreCase))
            {
                // 활성이 허용된 채 앱만 바뀌었는데 한동안 입력이 없었다면(입력 없는 창 바뀜) 확인된 때까지만 바로 쓰고 나머지는 보류한다.
                // 통째로 보류하면 파일에는 열림(O) 줄만 남아, 저장한 뒤 비정상 종료했을 때 바뀐 뒤 앱과 겹쳐 저장 시각까지 늘어난다
                long sure = ts;
                if (ActiveAllowed && watchApp == null)
                {
                    uint idleMs = env.IdleMs();
                    if (idleMs >= HoldWithoutInputMs) sure = Math.Max(active.StartTs, ConfirmedTs(ts, idleMs));
                }
                if (sure < ts) held.Add(new Held { Seg = Segment.Open('A', active.AppId, Clock.EndOf(active, sure), sure), EndTs = ts });
                Close(active, sure);
                active = null;
                activeFloorTs = ts;
            }
            if (active == null && want != null)
            {
                active = Segment.Open('A', want, now, ts);
                lastActiveApp = want;
                if (RunningAllowed && AppResolver.CountsAsRunning(want)) EnsureRunning(want, ts, now);
            }

            if (!RunningAllowed) CloseRunning(ts);
        }

        void SetWatch(string app, long ts, DateTime now, bool reconcile = true)
        {
            if (string.Equals(watchApp, app, StringComparison.OrdinalIgnoreCase)) return;
            watchApp = app;
            if (reconcile) ReconcileAt(ts, now);
        }

        void Toggle(ref Segment s, bool allowed, char kind, long ts, DateTime now)
        {
            if (allowed && s == null) s = Segment.Open(kind, "-", now, ts);
            else if (!allowed && s != null) { Close(s, ts); s = null; }
        }

        void EnsureRunning(string id, long ts, DateTime now)
        {
            if (!running.ContainsKey(id)) running[id] = Segment.Open('R', id, now, ts);
        }

        void CloseRunning(long ts)
        {
            foreach (var s in running.Values) Close(s, ts);
            running.Clear();
        }

        void CloseBefore(long cut)
        {
            CommitHeld(cut);
            ClearException();
            if (active != null && active.StartTs <= cut) { Close(active, cut); active = null; }
            if (used != null && used.StartTs <= cut) { Close(used, cut); used = null; }
            if (on != null && on.StartTs <= cut) { Close(on, cut); on = null; }
            var toClose = new List<string>();
            foreach (var kv in running) if (kv.Value.StartTs <= cut) toClose.Add(kv.Key);
            foreach (var id in toClose) { Close(running[id], cut); running.Remove(id); }
        }

        /// <summary>보류한 활성 구간 가운데 그 뒤에 입력이나 예외(소리·전체 화면)가 있었던 것은 그대로 쓴다.</summary>
        void SettleHeld(long ts)
        {
            if (held.Count == 0) return;
            long confirmedTs = ConfirmedTs(ts, env.IdleMs());
            while (held.Count > 0 && held[0].EndTs <= confirmedTs)
            {
                Close(held[0].Seg, held[0].EndTs);
                held.RemoveAt(0);
            }
        }

        /// <summary>보류한 활성 구간을 모두 쓴다. cutTs를 주면(자리 비움) 그 시각 뒤는 자른다.</summary>
        void CommitHeld(long? cutTs = null)
        {
            foreach (var h in held)
            {
                long end = h.EndTs;
                if (cutTs.HasValue && cutTs.Value < end) end = Math.Max(cutTs.Value, h.Seg.StartTs);
                Close(h.Seg, end);
            }
            held.Clear();
        }

        void CloseAll(long ts)
        {
            CommitHeld();
            ClearException();
            if (active != null) { Close(active, ts); active = null; }
            if (used != null) { Close(used, ts); used = null; }
            if (on != null) { Close(on, ts); on = null; }
            CloseRunning(ts);
        }

        void Close(Segment s, long endTs)
        {
            DateTime end = Clock.EndOf(s, endTs);
            writer.AddClosed(s, end);
            if (s.Kind == 'U')
            {
                DateTime today = env.Now().Date;
                RollDay(today);
                var from = s.Start < today ? today : s.Start;
                if (end > from) usedTodayClosed += (end - from).TotalSeconds;
            }
        }

        // ---------- 삭제·초기화 (화면 모드 요청) ----------

        /// <summary>해당 앱들의 기록을 지운다. 진행 중인 구간은 지금부터 새로 시작한다.</summary>
        public void DeleteApps(ICollection<string> ids)
        {
            Flush();   // 버퍼에 있던 줄까지 파일에 쓴 뒤 지운다
            var paths = ProcFiles.PathsOf(ids, env.PathOf);
            ProcFiles.Delete(writer.Dir, paths, env.Now());   // 정리 프로세스와 겹치면 여기서 멈춘다: 사용 기록을 지우기 전에
            WithProc(p => p.Deleted(paths));
            DataMaintenance.DeleteApps(writer.Dir, ids);
            env.ForgetAudio(ids);
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            if (lastActiveApp != null && set.Contains(lastActiveApp)) lastActiveApp = null;
            held.RemoveAll(h => set.Contains(h.Seg.AppId));   // 지운 앱의 보류분은 버린다
            long ts = env.Ts(); DateTime now = env.Now();
            if (!HasMissedGap(ts)) lastAliveTs = ts;
            if (active != null && set.Contains(active.AppId)) active = Restart(active, ts, now);
            foreach (var k in new List<string>(running.Keys))
                if (set.Contains(k)) running[k] = Restart(running[k], ts, now);
        }

        /// <summary>모든 기록을 지우고 지금부터 다시 기록한다.</summary>
        public void ResetAll()
        {
            held.Clear();
            Flush();
            DataMaintenance.ResetAll(writer.Dir);
            WithProc(p => p.Reset());
            env.ResetApps();
            ClearException();
            lastActiveApp = null;
            long ts = env.Ts(); DateTime now = env.Now();
            activeFloorTs = ts;
            usedDay = now.Date; usedTodayClosed = 0;
            if (on != null) on = Restart(on, ts, now);
            if (used != null) used = Restart(used, ts, now);
            if (active != null) { active = null; }
            CloseRunningSilently();
            RefreshForeground();
            ReconcileAt(ts, now);
            RefreshRunning();
        }

        static Segment Restart(Segment s, long ts, DateTime now)
        {
            return Segment.Open(s.Kind, s.AppId, now, ts);
        }

        void CloseRunningSilently() { running.Clear(); }

        // ---------- 저장 ----------

        public void Flush()
        {
            if (started) RecoverPrevious();
            DateTime now = env.Now();
            long ts = env.Ts();
            if (started && !suspended)
            {
                // 열린 구간(O) 뒤에 저장 시각(F)을 쓰면 그 사이는 모두 쓴 시간으로 읽힌다. 주기 작업보다 저장이 먼저 왔다면
                // 절전 알림 없이 잔 공백, 바뀐 시각, 자정(새 달 파일)을 여기서 먼저 나눈다
                if (HasMissedGap(ts)) Tick();
                else OnTimeChanged();
                lastAliveTs = ts;
                SplitAtMidnight(now);
                SettleHeld(ts);   // 통계 창이 저장을 요청했다면 보통 입력이 있었으니 보류분을 쓴다
            }
            var open = new List<Segment>();
            if (on != null) open.Add(on);
            if (used != null) open.Add(used);
            if (active != null) open.Add(active);
            open.AddRange(running.Values);
            writer.Flush(now, open);
            writer.AppendAppInfo(env.NewApps);
            WithProc(p => p.Flush());
        }
    }
}

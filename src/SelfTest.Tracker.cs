using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace UsageTracker
{
    // 자체 시험: 기록 상태 기계(Tracker)와 저장·복구
    static partial class SelfTest
    {
        static void T01_Basic()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(30); env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            env.At(90); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성 a", 30, Get(s.Active, "a.exe"));
            Near("활성 b", 60, Get(s.Active, "b.exe"));
            Near("PC 사용", 90, s.PcUsed);
            Near("PC 켜짐", 90, s.PcOn);
            True("실행 a ≥ 활성 a", Get(s.Running, "a.exe") >= Get(s.Active, "a.exe") - 0.5);
            True("실행 b ≥ 활성 b", Get(s.Running, "b.exe") >= Get(s.Active, "b.exe") - 0.5);
        }

        static void T02_Midnight()
        {
            var env = NewEnv(23, 59); string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            env.At(90); t.Tick();                 // 자정 이후 주기 작업 → 열린 구간 분할
            env.At(120); t.Shutdown();
            var d1 = Sum(dir, env.Base);
            var d2 = Sum(dir, env.Base.AddDays(1));
            Near("첫날 활성", 60, Get(d1.Active, "a.exe"));
            Near("다음날 활성", 60, Get(d2.Active, "a.exe"));
            Near("첫날 실행", 60, Get(d1.Running, "a.exe"));
            Near("다음날 켜짐", 60, d2.PcOn);
            True("월 파일이 하루 단위로 기록됨", File.Exists(SessionFormat.FileFor(dir, env.Base)));
        }

        static void T03_Idle()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            TicksTo(env, t, 100); env.At(100);    // 마지막 입력
            TicksTo(env, t, 360);
            True("300초 전에는 자리 비움 아님", !t.IsIdle);
            TicksTo(env, t, 480);                 // 420초 주기에서 320초 무입력 → 자리 비움
            True("자리 비움 상태", t.IsIdle);
            env.At(500); t.IdlePoll();            // 입력 복귀
            True("복귀", !t.IsIdle);
            TicksTo(env, t, 560); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성 = 100 + 60", 160, Get(s.Active, "a.exe"));
            Near("PC 사용 = 100 + 60", 160, s.PcUsed);
            Near("실행은 자리 비움 중에도 계속", 560, Get(s.Running, "a.exe"));
            Near("PC 켜짐", 560, s.PcOn);
        }

        static void T04_IdleAudio()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Audio.Add("a.exe");
            var t = NewTracker(env, dir);
            TicksTo(env, t, 100); env.At(100);
            TicksTo(env, t, 560);
            True("소리 재생 중이면 자리 비움 아님", !t.IsIdle);
            t.Shutdown();
            Near("활성 계속", 560, Get(Sum(dir, env.Base).Active, "a.exe"));
        }

        static void T05_IdleFullscreen()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Full = true;
            var t = NewTracker(env, dir);
            TicksTo(env, t, 100); env.At(100);
            TicksTo(env, t, 450);                 // 420초 주기까지 전체 화면 유지
            True("전체 화면이면 자리 비움 아님", !t.IsIdle);
            env.Full = false;
            TicksTo(env, t, 750);                 // 720초 주기(마지막 전체 화면 확인 + 300초)에서 판정 → 전체 화면 시청 시간(420초)은 보존
            True("전체 화면이 끝나면 자리 비움", t.IsIdle);
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성은 마지막 전체 화면 확인 시점까지 보존", 420, Get(s.Active, "a.exe"));
            Near("PC 사용도 함께 보존", 420, s.PcUsed);
        }

        static void T06_Pause()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            env.At(60); t.SetPause(15);
            env.At(120); t.SetPause(0);
            env.At(180); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성은 일시정지 동안 멈춤", 120, Get(s.Active, "a.exe"));
            Near("실행도 멈춤", 120, Get(s.Running, "a.exe"));
            Near("PC 사용은 계속", 180, s.PcUsed);
        }

        static void T07_Lock()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            env.At(60); t.SetLocked(true);
            env.At(120); t.SetLocked(false);
            env.At(180); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성", 120, Get(s.Active, "a.exe"));
            Near("실행", 120, Get(s.Running, "a.exe"));
            Near("PC 사용", 120, s.PcUsed);
            Near("PC 켜짐은 잠금 포함", 180, s.PcOn);
        }

        static void T08_Suspend()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.SetSuspended(true);
            env.At(120); t.SetSuspended(false);
            env.At(180); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("PC 켜짐은 절전 제외", 120, s.PcOn);
            Near("활성", 120, Get(s.Active, "a.exe"));
        }

        static void T09_TimeChange()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); env.WallOffset = 3600; t.OnTimeChanged();   // 시계가 1시간 앞으로
            env.At(120); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성 합계는 실제 경과만", 120, Get(s.Active, "a.exe"));
            True("두 구간으로 나뉨", s.ActiveSegments.Count == 2);
            if (s.ActiveSegments.Count == 2)
                True("두 번째 구간은 새 시각에서 시작", s.ActiveSegments[1].Start == env.Base.AddSeconds(3660));
        }

        static void T10_Recover()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(30); t.Flush();                // 저장 후
            env.At(45);                           // 저장하지 못하고 비정상 종료
            env.At(100);
            var t2 = NewTracker(env, dir);        // 다시 시작 → 복구
            env.At(110); t2.Shutdown();
            var s = Sum(dir, env.Base);
            Near("복구분(마지막 저장까지 30초) + 재시작 후 10초", 40, Get(s.Active, "a.exe"));
            Near("PC 켜짐", 40, s.PcOn);
        }

        static void T11_Gap()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.Tick();
            env.At(400); t.Tick();                // 340초 공백 (절전 알림 누락 등)
            env.At(460); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("공백은 마지막 주기 + 1주기까지만 인정", 180, Get(s.Active, "a.exe"));
        }

        static void T12_OpenWhileAlive()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(30); t.Flush();
            var segs = UsageReader.Read(dir, env.Base.Date, env.Base.Date.AddDays(1), env.Base.AddSeconds(50), true);
            var s = UsageReader.Summarize(segs, id => id, env.Base.Date, env.Base.Date.AddDays(1));
            Near("열린 활성 구간은 지금까지", 50, Get(s.Active, "a.exe"));
            segs = UsageReader.Read(dir, env.Base.Date, env.Base.Date.AddDays(1), env.Base.AddSeconds(50), false);
            s = UsageReader.Summarize(segs, id => id, env.Base.Date, env.Base.Date.AddDays(1));
            Near("기록 모드가 꺼져 있으면 마지막 저장까지", 30, Get(s.Active, "a.exe"));
        }

        static void T15_ExcludeRunning()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Fg = "explorer.exe";
            env.Visible.Add("explorer.exe");
            var t = NewTracker(env, dir);
            env.At(30); env.Fg = AppResolver.DesktopId; t.OnForeground((IntPtr)1);
            env.At(60); t.Tick();
            env.At(90); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("탐색기 활성은 기록", 30, Get(s.Active, "explorer.exe"));
            Near("바탕화면 활성은 기록", 60, Get(s.Active, AppResolver.DesktopId));
            True("탐색기 실행 시간 없음", Get(s.Running, "explorer.exe") == 0);
            True("바탕화면 실행 시간 없음", Get(s.Running, AppResolver.DesktopId) == 0);
        }

        static void T31_IdleAfterAudio()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Audio.Add("a.exe");
            var t = NewTracker(env, dir);
            TicksTo(env, t, 100); env.At(100);    // 재생 클릭 후 손 뗌
            TicksTo(env, t, 700);                 // 660초 주기까지 소리 재생으로 활성 유지
            True("소리 재생 중 활성 유지", !t.IsIdle);
            env.Audio.Clear();                    // 영상 종료
            TicksTo(env, t, 970);                 // 960초 주기(마지막 소리 확인 + 300초)에서 자리 비움 진입
            True("소리 끝난 뒤 자리 비움", t.IsIdle);
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("영상 시청 시간(660초) 보존", 660, Get(s.Active, "a.exe"));
            Near("PC 사용 시간 보존", 660, s.PcUsed);
        }

        static void T32_MidnightNoZeroLine()
        {
            var env = new FakeEnv { Base = new DateTime(2026, 3, 31, 23, 59, 0) };
            string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            env.At(90); t.Tick();                 // 4월 1일 00:00:30 → 자정·월말 분할
            env.At(120); t.Shutdown();
            int zeroLines = 0;
            foreach (var f in Directory.GetFiles(dir, "sessions-*.tsv"))
                foreach (var line in File.ReadAllLines(f, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length == 4 && "ARPU".IndexOf(p[0][0]) >= 0 && p[1] == p[2]) zeroLines++;
                }
            True("자정·월말 분할에서 0초 줄 없음 (실제 " + zeroLines + "개)", zeroLines == 0);
            Near("3월 31일 활성 60초", 60, Get(Sum(dir, env.Base).Active, "a.exe"));
            Near("4월 1일 활성 60초", 60, Get(Sum(dir, env.Base.AddDays(1)).Active, "a.exe"));
        }

        static void T34_LastUsedAndLongGapRecover()
        {
            // 1) 기록 모드가 꺼진 상태의 LastUsed는 now가 아니라 마지막 저장 시점이어야 한다
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(30); t.Flush();
            var now = env.Base.AddSeconds(120);
            var alive = UsageReader.LastUsed(dir, new[] { "a.exe" }, now, 'A', true);
            var dead = UsageReader.LastUsed(dir, new[] { "a.exe" }, now, 'A', false);
            True("살아 있으면 now", alive == now);
            True("꺼져 있으면 마지막 저장 시점(30초)", dead != null && Math.Abs((dead.Value - env.Base.AddSeconds(30)).TotalSeconds) <= 1);

            // 2) 같은 초에 시작한 묶음 CLI 앱 중 하나가 닫혀도 나머지가 열려 있으면 실행 중으로 판정
            string dir2 = NewDir();
            var t0 = new DateTime(2026, 3, 10, 0, 0, 0);
            File.WriteAllText(SessionFormat.FileFor(dir2, t0),
                "V\t1\r\n" +
                "O\tR\t2026-03-10 00:00:00\tcli:x.exe\r\n" +
                "O\tR\t2026-03-10 00:00:00\tcli:y.exe\r\n" +
                "R\t2026-03-10 00:00:00\t2026-03-10 00:05:00\tcli:x.exe\r\n" +
                "F\t2026-03-10 00:06:00\r\n", new UTF8Encoding(false));
            var now2 = t0.AddMinutes(10);
            True("같은 초 시작 그룹에서 열린 멤버 유지", UsageReader.LastUsed(dir2, new[] { "cli:x.exe", "cli:y.exe" }, now2, 'R', true) == now2);

            // 3) 2달 전 비정상 종료 후 복구 및 과거 달 조회 시 now까지 유령 시간 확장 방지
            string dir3 = NewDir();
            var jan = new DateTime(2026, 1, 15, 10, 0, 0);
            var env3 = new FakeEnv { Base = jan };
            var t3 = NewTracker(env3, dir3);
            env3.At(60); t3.Flush();   // 1월 15일 10:01 저장 후 비정상 종료
            var mar = new DateTime(2026, 3, 20, 10, 0, 0);
            var janSegs = UsageReader.Read(dir3, new DateTime(2026, 1, 1), new DateTime(2026, 2, 1), mar, true);
            var janSum = UsageReader.Summarize(janSegs, id => id, new DateTime(2026, 1, 1), new DateTime(2026, 2, 1));
            Near("미복구 과거 달 조회가 현재까지 번지지 않음", 60, Get(janSum.Active, "a.exe"));
            int rec = new SessionWriter(dir3).Recover(mar);
            True("2달 전 미복구 O 구간 복구됨", rec > 0);
        }

        static void T35_UwpRetryAndFullscreen()
        {
            // UWP 창 초기 fgApp=null 상태에서 다음 주기에 지연 인식
            var env = NewEnv(); env.Fg = null;
            string dir = NewDir();
            var t = NewTracker(env, dir);
            True("초기엔 활성 앱 없음", !t.HasActiveApp);
            env.At(10); env.Fg = "calc.exe";
            env.At(60); t.Tick();
            True("주기에 안쪽 UWP 앱 인식", t.HasActiveApp);
            env.At(120); t.Shutdown();
            Near("지연 인식 뒤 활성 60초 기록", 60, Get(Sum(dir, env.Base).Active, "calc.exe"));

            // 전체 화면 판정: 보조 모니터(작업 표시줄 없음)의 일반 최대화 창은 제외
            var mon = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            var maxRect = new Native.RECT { Left = -8, Top = -8, Right = 1928, Bottom = 1088 };
            var fullRect = new Native.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
            var partRect = new Native.RECT { Left = 0, Top = 0, Right = 1280, Bottom = 720 };
            True("일반 최대화 창(제목+테두리)은 전체 화면 아님", !RealEnv.IsFullscreenRect(maxRect, mon, true, Native.WS_CAPTION | Native.WS_THICKFRAME));
            True("테두리 없는 전체 화면(F11 등)은 전체 화면", RealEnv.IsFullscreenRect(fullRect, mon, false, 0));
            True("테두리 없는 최대화 창은 전체 화면", RealEnv.IsFullscreenRect(fullRect, mon, true, 0));
            True("부분 창은 전체 화면 아님", !RealEnv.IsFullscreenRect(partRect, mon, false, 0));
        }

        static void T36_IpcAndSuspend()
        {
            int op; string[] ids;
            True("lParam=0 거부", !RecorderLink.ParseData(IntPtr.Zero, out op, out ids));

            // 기존 단순 정수(1, 2)는 우연한 브로드캐스트 방지를 위해 거부해야 한다
            IntPtr cdsPtr = System.Runtime.InteropServices.Marshal.AllocHGlobal(System.Runtime.InteropServices.Marshal.SizeOf(typeof(RecorderLink.COPYDATASTRUCT)));
            IntPtr strPtr = System.Runtime.InteropServices.Marshal.StringToHGlobalUni("a.exe\nb.exe");
            try
            {
                var oldCds = new RecorderLink.COPYDATASTRUCT { dwData = (IntPtr)2, cbData = 0, lpData = IntPtr.Zero };
                System.Runtime.InteropServices.Marshal.StructureToPtr(oldCds, cdsPtr, false);
                True("매직 없는 dwData=2 거부", !RecorderLink.ParseData(cdsPtr, out op, out ids));

                var delCds = new RecorderLink.COPYDATASTRUCT { dwData = (IntPtr)DataMaintenance.OpDelete, cbData = ("a.exe\nb.exe".Length + 1) * 2, lpData = strPtr };
                System.Runtime.InteropServices.Marshal.StructureToPtr(delCds, cdsPtr, false);
                True("유효한 OpDelete 파싱", RecorderLink.ParseData(cdsPtr, out op, out ids) && op == DataMaintenance.OpDelete && ids.Length == 2 && ids[0] == "a.exe" && ids[1] == "b.exe");

                var rstCds = new RecorderLink.COPYDATASTRUCT { dwData = (IntPtr)DataMaintenance.OpReset, cbData = 0, lpData = IntPtr.Zero };
                System.Runtime.InteropServices.Marshal.StructureToPtr(rstCds, cdsPtr, false);
                True("유효한 OpReset 파싱", RecorderLink.ParseData(cdsPtr, out op, out ids) && op == DataMaintenance.OpReset && ids.Length == 0);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(strPtr);
                System.Runtime.InteropServices.Marshal.FreeHGlobal(cdsPtr);
            }

            // SetSuspended 중복 호출 시 상태가 실제로 바뀐 첫 호출만 true
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            True("첫 절전 전환만 true", t.SetSuspended(true) && !t.SetSuspended(true));
            True("첫 복귀 전환만 true", t.SetSuspended(false) && !t.SetSuspended(false));
            t.Shutdown();
        }

        static void T37_FlushPartialFailure()
        {
            // 3월·4월 파일에 쓸 게 있는데 4월 파일 자리가 폴더라 쓰기가 실패하는 상황
            string dir = NewDir();
            var w = new SessionWriter(dir);
            var mar = new DateTime(2026, 3, 31, 23, 0, 0);
            var apr = new DateTime(2026, 4, 1, 0, 10, 0);
            w.AddClosed(new Segment { Kind = 'A', AppId = "a.exe", Start = mar }, mar.AddMinutes(10));
            w.AddClosed(new Segment { Kind = 'A', AppId = "b.exe", Start = apr }, apr.AddMinutes(10));
            string aprFile = SessionFormat.FileFor(dir, apr);
            Directory.CreateDirectory(aprFile);
            bool threw = false;
            try { w.Flush(apr.AddMinutes(10), new Segment[0]); } catch { threw = true; }
            True("4월 파일 쓰기 실패", threw);

            Directory.Delete(aprFile);
            w.Flush(apr.AddMinutes(15), new Segment[0]);   // 재시도
            Near("3월 활성 600초 (중복 없음)", 600, Get(Sum(dir, mar).Active, "a.exe"));
            Near("4월 활성 600초", 600, Get(Sum(dir, apr).Active, "b.exe"));
            int headers = 0;
            foreach (var line in File.ReadAllLines(aprFile, Encoding.UTF8)) if (line.StartsWith("V\t")) headers++;
            True("4월 파일 V 줄 1개 (실제 " + headers + "개)", headers == 1);
        }

        static void T38_Exclude()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Fg = "game.exe"; env.Visible.Add("game.exe"); env.Visible.Add("b.exe");
            var t = new Tracker(env, new SessionWriter(dir)) { IdleThresholdMs = 300 * 1000, TickIntervalMs = 60 * 1000 };
            t.SetExcluded(new[] { "GAME.exe" });  // 시작 전 지정 (대소문자 무시)
            t.Start();
            env.At(60); t.Tick(); env.At(120); t.Tick();
            env.Fg = "a.exe"; t.OnForeground((IntPtr)1);   // 다른 앱으로
            env.At(180); t.Tick();
            t.SetExcluded(new[] { "game.exe", "a.exe" });  // 기록 중에 a.exe도 제외
            env.At(240); t.Tick();
            t.SetExcluded(new string[0]);                   // 제외 해제
            env.At(300); t.Tick();
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("제외 앱 활성 0", 0, Get(s.Active, "game.exe"));
            Near("제외 앱 실행: 제외 해제 뒤 60초만", 60, Get(s.Running, "game.exe"));
            Near("다른 앱 실행은 그대로", 300, Get(s.Running, "b.exe"));
            Near("기록 중 제외: 앞 60초 + 해제 뒤 60초", 120, Get(s.Active, "a.exe"));
            Near("제외해도 PC 사용 시간은 그대로", 300, s.PcUsed);
        }

        static void T39_WatchOtherMonitor()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Fg = "a.exe"; env.Audio.Add("v.exe"); env.Watched = "v.exe";
            var t = NewTracker(env, dir);
            env.At(100);                          // 마지막 입력, 이후 보조 모니터 영상 시청
            TicksTo(env, t, 700);
            True("보조 모니터 시청 중 자리 비움 아님", !t.IsIdle && t.NeedsIdlePoll);
            env.At(710); True("입력 돌아옴", t.IdlePoll());
            True("시청 끝나면 짧은 확인 중지", !t.NeedsIdlePoll);
            env.At(760); t.Tick();
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("영상 앱 활성: 마지막 입력(100)부터 입력 복귀(710)까지", 610, Get(s.Active, "v.exe"));
            Near("맨 앞 앱 활성: 0–100 + 710–760", 150, Get(s.Active, "a.exe"));
            Near("PC 사용 시간 이어짐", 760, s.PcUsed);

            // 시청 중 소리가 끝나면 자리 비움 (마지막으로 소리를 확인한 때까지 인정)
            var env2 = NewEnv(); string dir2 = NewDir();
            env2.Fg = "a.exe"; env2.Audio.Add("v.exe"); env2.Watched = "v.exe";
            var t2 = NewTracker(env2, dir2);
            env2.At(100);
            TicksTo(env2, t2, 600);
            env2.Audio.Clear();
            TicksTo(env2, t2, 910);
            True("소리 끝나면 자리 비움", t2.IsIdle);
            t2.Shutdown();
            Near("영상 앱 활성: 100–600", 500, Get(Sum(dir2, env2.Base).Active, "v.exe"));

            // 가려지거나 같은 모니터라 시청이 아니면(Watched 없음) 기존대로 자리 비움
            var env3 = NewEnv(); string dir3 = NewDir();
            env3.Fg = "a.exe"; env3.Audio.Add("music.exe");
            var t3 = NewTracker(env3, dir3);
            env3.At(100);
            TicksTo(env3, t3, 500);
            True("배경음악만 있으면 자리 비움", t3.IsIdle);
            t3.Shutdown();
            Near("배경음악 앱 활성 없음", 0, Get(Sum(dir3, env3.Base).Active, "music.exe"));
        }

        static void T40_TodayUsed()
        {
            var env = NewEnv(23, 58); string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            env.At(60); t.Tick();
            Near("열린 사용 시간 포함", 60, t.TodayUsedSeconds());
            env.At(180); t.Tick();                // 자정(120초) 지나 날짜 바뀜
            Near("자정 뒤에는 오늘 것만", 60, t.TodayUsedSeconds());
            t.Shutdown();
            Near("파일에서 읽은 오늘 사용 시간", 60, SessionWriter.TodayUsedSeconds(dir, env.Now()));
            var t2 = new Tracker(env, new SessionWriter(dir));
            t2.SeedTodayUsed(env.Now(), SessionWriter.TodayUsedSeconds(dir, env.Now()));
            Near("다시 시작해도 이어짐", 60, t2.TodayUsedSeconds());
        }

        static void T43_WatchAfterExceptionAndPause()
        {
            // 주 모니터에서 전체 화면 시청(600초) 뒤 종료, 곧바로 보조 모니터 영상(v.exe)으로 넘어갈 때
            // 주 모니터 시청 시간이 마지막 입력(100초)까지 되감겨 지워지지 않아야 한다
            var env = NewEnv(); string dir = NewDir();
            env.Fg = "a.exe"; env.Full = true;
            var t = NewTracker(env, dir);
            TicksTo(env, t, 100); env.At(100);
            TicksTo(env, t, 600);                 // 600초 주기까지 a.exe 전체 화면
            env.Full = false;
            env.Audio.Add("v.exe"); env.Watched = "v.exe";
            TicksTo(env, t, 720);                 // 660초 주기에서 보조 모니터 시청 전환 → 600초부터 v.exe
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("주 모니터 시청(600초) 보존", 600, Get(s.Active, "a.exe"));
            Near("보조 모니터 시청(600-720초) 기록", 120, Get(s.Active, "v.exe"));

            // 보조 모니터 시청 중 일시정지하면 watchApp이 비워져 재개 시 오래된 watchApp으로 복귀하지 않음
            var env2 = NewEnv(); string dir2 = NewDir();
            env2.Fg = "a.exe"; env2.Audio.Add("v.exe"); env2.Watched = "v.exe";
            var t2 = NewTracker(env2, dir2);
            env2.At(100);
            TicksTo(env2, t2, 500);
            True("보조 모니터 시청 진입", t2.NeedsIdlePoll && !t2.IsIdle);
            env2.T = 500; t2.SetPause(15);
            True("일시정지 시 시청 상태 해제", !t2.NeedsIdlePoll);
            env2.Audio.Clear(); env2.Watched = null;
            env2.T = 560; t2.SetPause(0);         // 타이머 자동 재개(입력 없음)
            env2.T = 620; t2.Shutdown();
            var s2 = Sum(dir2, env2.Base);
            Near("재개 후에는 맨 앞 앱(a.exe) 기록", 160, Get(s2.Active, "a.exe"));
        }

        static void T48_StaleForeground()
        {
            // 캡처 화면(창 2)이 닫힌 뒤 늦게 온 알림으로 앱이 비었는데, 실제 맨 앞은 b.exe(창 3)인 경우
            var env = NewEnv(); string dir = NewDir();
            env.Windows[(IntPtr)2] = null;
            env.Windows[(IntPtr)3] = "b.exe";
            var t = NewTracker(env, dir);
            True("앱이 잡혀 있으면 다시 확인 안 함", !t.NeedsForegroundPoll);
            env.At(30); env.FgHwnd = (IntPtr)3; t.OnForeground((IntPtr)2);
            True("앱 없음 → 다시 확인 필요", t.NeedsForegroundPoll);
            env.At(31); True("다시 확인에서 b.exe로 전환", t.PollForeground());
            True("전환 뒤 다시 확인 끝", !t.NeedsForegroundPoll);

            // 작업 표시줄(창 4)이 계속 맨 앞이면 같은 창이라 아무것도 바꾸지 않음
            env.Windows[(IntPtr)4] = null;
            env.At(60); env.FgHwnd = (IntPtr)4; t.OnForeground((IntPtr)4);
            env.At(61); True("같은 창이면 변화 없음", !t.PollForeground());
            True("일시정지 중에는 다시 확인 안 함", PauseStopsPoll(t, env));
            env.At(90); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("a.exe 0-30초", 30, Get(s.Active, "a.exe"));
            Near("b.exe 31-60초 (빈 시간 1초)", 29, Get(s.Active, "b.exe"));
        }

        static void T50_ForegroundPollWindow()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Windows[(IntPtr)2] = null;          // 앱으로 잡히지 않는 창 (바탕 화면 등)
            env.Windows[(IntPtr)3] = "b.exe";
            env.Windows[(IntPtr)4] = "c.exe";
            var t = NewTracker(env, dir);
            env.At(30); env.FgHwnd = (IntPtr)2; t.OnForeground((IntPtr)2);
            True("앱 없음 → 잠깐 다시 확인", t.NeedsForegroundPoll);
            env.T = 30 + Tracker.ForegroundPollWindowMs / 1000.0 + 1;
            True("기한이 지나면 1초 확인을 멈춤", !t.NeedsForegroundPoll);

            env.FgHwnd = (IntPtr)3;                 // 알림 없이 b.exe가 맨 앞으로
            TicksTo(env, t, 60);
            True("주기 작업이 바뀐 맨 앞 창을 잡음", t.StatusText() == "기록 중: b.exe");

            env.At(90); env.FgHwnd = (IntPtr)4;
            t.SetExcluded(new[] { "c.exe" });
            t.OnForeground((IntPtr)4);
            True("기록 제외 앱이 맨 앞이면 다시 확인하지 않음", !t.NeedsForegroundPoll);
            TicksTo(env, t, 120);
            True("제외 앱이 맨 앞인 동안 주기 작업도 바꾸지 않음", !t.HasActiveApp);
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("a.exe 0-30초", 30, Get(s.Active, "a.exe"));
            Near("b.exe 60-90초", 30, Get(s.Active, "b.exe"));
            Near("c.exe 기록 없음", 0, Get(s.Active, "c.exe"));
        }

        static void T51_PauseClockDisplay()
        {
            // 1) 일시정지 기한이 지났는데 타이머가 오지 않아도 주기 작업에서 재개
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.SetPause(1);              // 120초까지
            TicksTo(env, t, 180);
            True("주기 작업에서 재개", !t.IsPaused);
            t.Shutdown();
            Near("활성 0-60 + 120-180", 120, Get(Sum(dir, env.Base).Active, "a.exe"));

            // 2) 작은 시각 보정은 구간을 나누지 않고, 큰 변경은 나눈다
            var env2 = NewEnv(); string dir2 = NewDir();
            var t2 = NewTracker(env2, dir2);
            env2.At(60); env2.WallOffset = 1;
            True("1초 보정은 무시", !t2.OnTimeChanged());
            env2.At(90); env2.WallOffset = 3600;
            True("1시간 변경은 반영", t2.OnTimeChanged());
            env2.At(120); t2.Shutdown();
            var s2 = Sum(dir2, env2.Base);
            True("작은 보정으로는 나뉘지 않음 (구간 2개)", s2.ActiveSegments.Count == 2);

            // 3) 화면 꺼짐은 잠금처럼: 잠금과 겹쳐도 둘 다 풀릴 때까지 멈춤
            var env3 = NewEnv(); string dir3 = NewDir();
            env3.Visible.Add("a.exe");
            var t3 = NewTracker(env3, dir3);
            env3.At(60); t3.SetDisplayOff(true);
            True("상태: 화면 꺼짐", t3.StatusText() == "화면 꺼짐");
            env3.At(120); t3.SetLocked(true);
            env3.At(150); t3.SetDisplayOff(false);
            True("잠금이 남아 있으면 계속 멈춤", t3.IsLocked);
            env3.At(180); t3.SetLocked(false);
            env3.At(240); t3.Shutdown();
            var s3 = Sum(dir3, env3.Base);
            Near("활성 0-60 + 180-240", 120, Get(s3.Active, "a.exe"));
            Near("실행도 멈춤", 120, Get(s3.Running, "a.exe"));
            Near("PC 사용도 멈춤", 120, s3.PcUsed);
            Near("PC 켜짐은 계속", 240, s3.PcOn);
        }

        static bool PauseStopsPoll(Tracker t, FakeEnv env)
        {
            t.SetPause(-1);
            bool stopped = !t.NeedsForegroundPoll;
            t.SetPause(0);
            return stopped && t.NeedsForegroundPoll;
        }

        static void T45_WatchBoundaryFloor()
        {
            // 1) 일시정지 자동 재개 직후 active가 비어 있을 때(작업 표시줄·제외 앱), 보조 모니터 시청이 일시정지 구간으로 되감기지 않아야 한다
            var env = NewEnv(); string dir = NewDir();
            env.Fg = null;
            var t = NewTracker(env, dir);
            env.At(100); t.SetPause(3);
            TicksTo(env, t, 280);                 // 100–280초 일시정지 (정상 1분 주기 유지, 공백 없음)
            t.SetPause(0);                        // 280초 입력 없이 자동 재개
            env.Audio.Add("v.exe"); env.Watched = "v.exe";
            TicksTo(env, t, 420);                 // 420초 주기에서 idleMs=320초이지만 재개 시각(280) 이전으로 되감지 않음
            t.Shutdown();
            Near("일시정지 구간 미침범: 재개(280) 뒤 140초만 기록", 140, Get(Sum(dir, env.Base).Active, "v.exe"));

            // 2) 자정 분할 직후 active가 비어 있을 때, 보조 모니터 시청이 전날로 되감기지 않아야 한다
            var env2 = NewEnv(23, 57); string dir2 = NewDir();
            env2.Fg = null;
            var t2 = NewTracker(env2, dir2);
            env2.At(0);
            env2.Audio.Add("v.exe"); env2.Watched = "v.exe";
            TicksTo(env2, t2, 300);               // 180초(00:00) 자정 분할, 300초(00:02) idleMs=300초 → 00:00부터만 v.exe
            t2.Shutdown();
            Near("자정 이전(전날) 미침범", 0, Get(Sum(dir2, env2.Base).Active, "v.exe"));
            Near("자정 이후(오늘) 120초만 기록", 120, Get(Sum(dir2, env2.Base.AddDays(1)).Active, "v.exe"));
        }

        static void T53_ForegroundRecoveryAndPrivacy()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Windows[(IntPtr)1] = "a.exe";
            env.Windows[(IntPtr)2] = "game.exe";
            env.Windows[(IntPtr)3] = "b.exe";
            env.Windows[(IntPtr)4] = null;
            env.Windows[(IntPtr)5] = null;
            var t = NewTracker(env, dir);
            t.SetExcluded(new[] { "game.exe" });

            // 1) fgApp이 있는 상태에서 창 바뀜 알림이 빠져도 1분 주기 Tick이 실제 맨 앞 창(b.exe)으로 보정
            env.At(20); env.FgHwnd = (IntPtr)1; t.OnForeground((IntPtr)1);
            env.At(60); env.FgHwnd = (IntPtr)3;   // OnForeground 누락 시뮬레이션
            t.Tick();
            True("Tick에서 누락된 창 전환 복구", t.StatusText().Contains("b.exe"));

            // 2) 느린 UWP 프레임(같은 핸들)이 500ms 뒤에 내부 창을 만들면 retrySameWindow로 1초 폴링에서 복구
            env.At(70); env.FgHwnd = (IntPtr)4; t.OnForeground((IntPtr)4);
            True("미인식 창은 1초 폴링 대상", t.NeedsForegroundPoll);
            env.Windows[(IntPtr)4] = "calc.exe";
            env.At(71);
            True("일반 폴링은 같은 핸들 무시", !t.PollForeground(false));
            True("UWP 재확인 폴링은 같은 핸들 복구", t.PollForeground(true) && !t.NeedsForegroundPoll && t.HasActiveApp);

            // 3) 삭제·제외·전체 초기화 시 트레이 툴팁의 마지막 앱 이름(lastActiveApp)도 비워진다
            env.At(80); env.FgHwnd = (IntPtr)5; t.OnForeground((IntPtr)5);   // 작업 표시줄
            True("삭제 전에는 마지막 앱 표시", t.StatusText() == "기록 중: calc.exe");
            t.DeleteApps(new[] { "calc.exe" });
            True("삭제 후 마지막 앱 이름 제거", t.StatusText() == "기록 중");

            env.At(90); env.FgHwnd = (IntPtr)3; t.OnForeground((IntPtr)3);
            env.At(95); env.FgHwnd = (IntPtr)5; t.OnForeground((IntPtr)5);
            t.SetExcluded(new[] { "game.exe", "b.exe" });
            True("제외 후 마지막 앱 이름 제거", t.StatusText() == "기록 중");

            env.At(100); env.FgHwnd = (IntPtr)1; t.OnForeground((IntPtr)1);
            env.At(105); env.FgHwnd = (IntPtr)5; t.OnForeground((IntPtr)5);
            t.ResetAll();
            True("초기화 후 마지막 앱 이름 제거", t.StatusText() == "기록 중");

            t.Shutdown();
        }

        static void T63_HeldActiveOnSwitchWithoutInput()
        {
            // 1) 입력 없이 창이 바뀐 뒤 자리 비움: 바뀌기 전 앱도 마지막 입력 시각(100초)까지만
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(100);
            TicksTo(env, t, 170);
            env.T = 178; env.Fg = "b.exe"; t.OnForeground((IntPtr)1);   // 알림 창이 앞으로 (입력 없음)
            TicksTo(env, t, 480);                                       // 420초 주기에서 자리 비움
            True("자리 비움 상태", t.IsIdle);
            t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("바뀌기 전 앱은 마지막 입력까지", 100, Get(s.Active, "a.exe"));
            Near("입력 없이 앞으로 온 앱은 0", 0, Get(s.Active, "b.exe"));
            Near("PC 사용도 마지막 입력까지", 100, s.PcUsed);

            // 2) 입력 없이 창이 바뀌고 저장한 뒤 입력이 돌아옴: 그대로 한 번만 쓴다
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(100);
            TicksTo(env, t, 170);
            env.T = 178; env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            TicksTo(env, t, 190); t.Flush();                            // 보류 중 저장
            env.At(200);                                                // 입력 복귀
            TicksTo(env, t, 300); t.Shutdown();
            s = Sum(dir, env.Base);
            Near("입력이 돌아오면 바뀌기 전 앱은 그대로", 178, Get(s.Active, "a.exe"));
            Near("바뀐 뒤 앱", 122, Get(s.Active, "b.exe"));
            Near("PC 사용", 300, s.PcUsed);

            // 3) 마지막 입력 직후(30초 미만)의 창 바뀜은 보류하지 않는다 (작은 차이는 기존대로)
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(100);
            env.T = 110; env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            TicksTo(env, t, 480);
            t.Shutdown();
            s = Sum(dir, env.Base);
            Near("30초 안의 창 바뀜은 바로 기록", 110, Get(s.Active, "a.exe"));

            // 4) 보류 중 앱 기록 삭제: 보류분도 버린다
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(100);
            env.T = 178; env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            t.DeleteApps(new[] { "a.exe" });
            env.At(200); TicksTo(env, t, 300); t.Shutdown();
            s = Sum(dir, env.Base);
            Near("삭제한 앱은 보류분도 남지 않음", 0, Get(s.Active, "a.exe"));

            // 5) 소리 예외(영상 시청) 중 입력 없는 창 바뀜 뒤에도 예외 시각으로 보류분이 정산돼 중복 O가 남지 않음
            env = NewEnv(); dir = NewDir();
            env.Audio.Add("a.exe");
            t = NewTracker(env, dir);
            TicksTo(env, t, 60); t.Flush();                             // a.exe O 줄 기록
            env.T = 100; env.Fg = "b.exe"; t.OnForeground((IntPtr)1);   // 입력 없이 알림 창으로 전환 → a.exe 보류
            env.T = 105; env.Fg = "a.exe"; t.OnForeground((IntPtr)1);   // 다시 a.exe로 복귀 (입력 없음)
            TicksTo(env, t, 300); t.Flush();                            // 소리 예외(lastExceptionTs)로 보류분 정산 후 저장
            var t2 = NewTracker(env, dir);                              // 비정상 종료·복구 시뮬레이션
            env.T = 300; t2.Shutdown();
            s = Sum(dir, env.Base);
            Near("영상 시청 중 보류 정산 뒤 비정상 종료해도 중복 집계 없음", 295, Get(s.Active, "a.exe"));
            Near("잠깐 뜬 알림 창 시간 보존", 5, Get(s.Active, "b.exe"));

            // 6) 보류 중에 저장한 뒤 비정상 종료: 확실한 부분(마지막 입력까지)만 남고, 바뀐 뒤 앱과 겹치지 않음
            env = NewEnv(); dir = NewDir();
            env.Windows[(IntPtr)1] = "a.exe"; env.Windows[(IntPtr)2] = "b.exe"; env.Windows[(IntPtr)3] = "c.exe";
            t = NewTracker(env, dir);
            env.At(100); t.Flush();                                                        // a.exe O 줄 기록
            env.T = 200; env.FgHwnd = (IntPtr)2; t.OnForeground((IntPtr)2); t.Flush();     // 입력 없이 바뀜 → 보류, b.exe O 줄 기록
            env.T = 250; env.FgHwnd = (IntPtr)3; t.OnForeground((IntPtr)3);                // 또 바뀜 (b.exe는 전부 입력 없는 시간)
            env.T = 300; t.Flush();
            env.T = 310; t2 = NewTracker(env, dir); t2.Shutdown();
            s = Sum(dir, env.Base);
            Near("바뀌기 전 앱은 마지막 입력까지", 100, Get(s.Active, "a.exe"));
            Near("입력 없이 지나간 앱은 없음", 0, Get(s.Active, "b.exe"));
            Near("마지막 앱은 저장 시각까지", 50, Get(s.Active, "c.exe"));

            // 7) 자체 업데이트가 남긴 옛 실행 파일 이름은 원래 앱 ID로
            True("X.exe.old → x.exe", AppResolver.IdOf(@"C:\p\UsageTracker.exe.old") == "usagetracker.exe");
            True("X.exe.<시각>.old → x.exe", AppResolver.IdOf(@"C:\p\UsageTracker.exe.20261209141236.old") == "usagetracker.exe");
            True("다른 이름은 그대로", AppResolver.IdOf(@"C:\p\Setup.EXE") == "setup.exe" && AppResolver.IdOf(@"C:\p\notes.old") == "notes.old");
        }

        static void T64_MissedSleepBeforeTick()
        {
            // 1) 보조 모니터 시청 중 절전 알림 없이 2시간 잠. 깨운 입력은 2초 확인(IdlePoll)이 주기 작업보다 먼저 본다
            var env = NewEnv(); string dir = NewDir();
            env.Audio.Add("v.exe"); env.Watched = "v.exe";
            var t = NewTracker(env, dir);
            env.At(100);
            TicksTo(env, t, 600);
            True("시청 중", t.NeedsIdlePoll && !t.IsIdle);
            env.Audio.Clear(); env.Watched = null;
            env.At(7800); True("입력 돌아옴", t.IdlePoll());
            env.At(7860); t.Tick(); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("시청 시간에 잔 시간이 들어가지 않음 (100–660)", 560, Get(s.Active, "v.exe"));
            Near("깬 뒤에는 맨 앞 앱", 160, Get(s.Active, "a.exe"));
            Near("PC 사용 0–660 + 60", 720, s.PcUsed);
            Near("PC 켜짐도 같음 (깬 직후부터 다시)", 720, s.PcOn);

            // 2) 자리 비움 중 잠 → 입력으로 깸 → 1분 안에 또 잠: 두 번째 잔 시간도 끊는다
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(60);
            TicksTo(env, t, 420);
            True("자리 비움", t.IsIdle);
            env.At(4020); t.IdlePoll();
            env.At(7650); t.Tick();
            env.At(7710); t.Shutdown();
            s = Sum(dir, env.Base);
            Near("PC 사용 60 + 60 + 60", 180, s.PcUsed);
            Near("활성도 같음", 180, Get(s.Active, "a.exe"));

            // 3) 깬 직후 1분 안에 설정을 저장해 쓰던 앱을 기록 제외: 잔 시간은 그 앱의 시간이 아니다
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(60); t.Tick();
            env.At(7260); t.SetExcluded(new[] { "a.exe" });
            env.At(7320); t.Shutdown();
            Near("제외 전까지만 (0–120)", 120, Get(Sum(dir, env.Base).Active, "a.exe"));

            // 4) 깬 직후 주기 작업보다 저장이 먼저 오고, 곧 비정상 종료
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(60); t.Tick(); t.Flush();
            env.At(7260); t.Flush();
            env.At(7270); t = NewTracker(env, dir); t.Shutdown();
            Near("잔 시간은 PC 켜짐이 아님 (0–120)", 120, Sum(dir, env.Base).PcOn);
        }

        static void T65_WatchStartNoOverlap()
        {
            // 마지막 입력(100초) 뒤 입력 없이 앞 앱이 닫혀(190초) 맨 앞이 비고, 보조 모니터 영상을 계속 봄
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(100);
            TicksTo(env, t, 180);
            env.T = 190; env.Fg = null; t.OnForeground((IntPtr)2);
            env.Audio.Add("v.exe"); env.Watched = "v.exe";
            TicksTo(env, t, 600); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("앞 앱 0–190", 190, Get(s.Active, "a.exe"));
            Near("시청은 앞 앱이 끝난 때부터 190–600", 410, Get(s.Active, "v.exe"));
            Near("활성 합계 = PC 사용", s.PcUsed, Get(s.Active, "a.exe") + Get(s.Active, "v.exe"));
        }

        static void T66_NoResolveWhilePaused()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.Tick(); t.SetPause(-1);
            env.Fg = "secret.exe"; t.OnForeground((IntPtr)2);
            TicksTo(env, t, 480);
            True("일시정지 중 자리 비움", t.IsPaused && t.IsIdle);
            env.Resolves = 0;
            env.At(500); t.IdlePoll();                       // 자리로 돌아옴
            t.SetExcluded(new[] { "x.exe" });                // 설정 저장
            t.ResetAll();                                    // 전체 초기화
            True("일시정지 중에는 확인하지 않음 (실제 " + env.Resolves + "번)", env.Resolves == 0);
            env.At(560); t.SetPause(0);
            env.At(620); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("다시 시작한 뒤부터 기록", 60, Get(s.Active, "secret.exe"));
            Near("PC 사용은 초기화 뒤 계속", 120, s.PcUsed);

            env = NewEnv(); t = NewTracker(env, NewDir());
            env.At(60); t.SetLocked(true); env.Resolves = 0;
            t.SetExcluded(new[] { "x.exe" });
            True("잠금 중에도 확인하지 않음", env.Resolves == 0);
        }

        static void T67_StartWithLockedFile()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.Tick(); t.Flush();                 // 이 상태로 비정상 종료 (O 줄이 남는다)
            env.At(120);
            Tracker t2;
            using (new FileStream(SessionFormat.FileFor(dir, env.Base), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                t2 = NewTracker(env, dir);                   // 다른 프로그램이 기록 파일을 잡고 있음
                True("잠긴 동안의 저장은 실패로 알린다", Throws(t2.Flush) is IOException);
            }
            env.At(180); t2.Tick(); t2.Flush();
            env.At(7380); t2.Tick();                         // 절전 알림 없이 2시간 잠
            env.At(7440); t2.Tick(); t2.Shutdown();
            var s = Sum(dir, env.Base);
            Near("활성 0–60 + 120–240 + 60", 240, Get(s.Active, "a.exe"));
            Near("PC 사용도 같음", 240, s.PcUsed);
        }

        static void T70_TornLastLine()
        {
            // 정전·블루 스크린 뒤 끝이 0으로 채워지거나(NTFS) 줄 중간에서 잘린 파일에 이어 쓴다: 다시 시작해 처음 쓰는 줄은 옛 구간을 닫는 줄이다
            foreach (var tail in new[] { new string('\0', 40), "A\t2026-03-10 10:0" })
            {
                var env = NewEnv(); string dir = NewDir();
                var t = NewTracker(env, dir);
                env.At(60); t.Tick(); t.Flush();
                File.AppendAllText(SessionFormat.FileFor(dir, env.Base), tail, AtomicFile.Utf8NoBom);   // 여기서 꺼짐
                env.At(600); env.Fg = "b.exe";
                t = NewTracker(env, dir);
                for (double s1 = 660; s1 <= 4200; s1 += 60) { env.At(s1); t.Tick(); }
                t.Flush();                                    // 1시간 쓰고 또 비정상 종료
                env.At(4800); t = NewTracker(env, dir); t.Shutdown();
                var s = Sum(dir, env.Base);
                string what = tail[0] == '\0' ? " (0으로 채워짐)" : " (줄이 잘림)";
                Near("처음 쓰던 앱은 꺼지기 전 60초만" + what, 60, Get(s.Active, "a.exe"));
                Near("다시 켠 뒤 1시간" + what, 3600, Get(s.Active, "b.exe"));
                Near("PC 사용" + what, 3660, s.PcUsed);
                Near("PC 켜짐" + what, 3660, s.PcOn);
            }
        }

        static void T68_ClockAndTimeZone()
        {
            // 1) 시각 변경 메시지 없이 벽시계가 9시간 바뀜 (시간대 변경): 다음 주기부터 새 시각으로 기록
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.Tick();
            env.At(90); env.WallOffset = 9 * 3600;
            env.At(120); t.Tick();
            env.At(180); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("합계는 그대로", 180, Get(s.Active, "a.exe"));
            Near("바뀐 뒤 구간은 새 시각(19시)에", 60, s.HourlyActive["a.exe"][19]);
            Near("PC 사용도 새 시각으로", 180, s.PcUsed);

            // 시각이 바뀐 직후 주기 작업보다 저장(통계 창 열기 등)이 먼저 오고, 바로 비정상 종료
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(60); t.Tick(); t.Flush();
            env.At(90); env.WallOffset = 9 * 3600; t.Flush();
            env.At(100); t = NewTracker(env, dir); t.Shutdown();
            Near("바뀐 9시간은 쓴 시간이 아님", 90, Sum(dir, env.Base).PcUsed);

            // 시각이 바뀐 직후 종료: 열린 구간을 남기지 않는다
            env = NewEnv(); dir = NewDir();
            t = NewTracker(env, dir);
            env.At(60); t.Tick(); t.Flush();
            env.At(90); env.WallOffset = 9 * 3600; t.Shutdown();
            True("종료 때 모두 닫힘", new SessionWriter(dir).Recover(env.Now()) == 0);
            Near("종료 전까지", 90, Sum(dir, env.Base).PcUsed);

            // 2) .NET은 시간대를 한 번 읽고 기억한다. 프로세스를 켠 뒤 시간대가 바뀐 상황을 만들어 본다
            var offset = TimeSpan.FromMinutes(Math.Round((DateTime.Now - DateTime.UtcNow).TotalMinutes));
            try
            {
                FakeStaleTimeZone(TimeZoneInfo.FindSystemTimeZoneById(offset == TimeSpan.Zero ? "Tokyo Standard Time" : "UTC"));
                True("시험 준비: .NET 시각이 옛 시간대", Math.Abs((DateTime.UtcNow + offset - DateTime.Now).TotalMinutes) > 30);
                var now = new RealEnv(new AppResolver(new Dictionary<string, AppInfo>())).Now();
                True("기록 시각은 지금 시간대", Math.Abs((DateTime.UtcNow + offset - now).TotalSeconds) < 5);
                True("그 뒤 .NET 시각도 맞음", Math.Abs((DateTime.UtcNow + offset - DateTime.Now).TotalSeconds) < 5);
            }
            finally { TimeZoneInfo.ClearCachedData(); }
        }

        /// <summary>.NET이 기억해 둔 지역 시간대를 tz로 바꿔 놓는다 (켠 뒤 Windows 시간대가 바뀐 프로세스 흉내).</summary>
        static void FakeStaleTimeZone(TimeZoneInfo tz)
        {
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            object cached = typeof(TimeZoneInfo).GetField("s_cachedData", F).GetValue(null);
            cached.GetType().GetField("m_localTimeZone", F).SetValue(cached, tz);
            var year = cached.GetType().GetField("m_oneYearLocalFromUtc", F);
            year.SetValue(cached, year.FieldType.GetConstructors(F)[0].Invoke(new object[] { DateTime.UtcNow.Year, tz.BaseUtcOffset, null }));
        }

        // 조용한 장면이나 잠깐 앞에 뜬 창 때문에 시청이 끝난 것으로 보면, 입력이 돌아올 때까지 남은 영상이 통째로 빠진다
        static void T72_WatchSurvivesShortBreak()
        {
            // 15분 뒤 4분 동안 조용하다가 다시 소리가 남 (1시간 내내 입력 없음)
            var env = NewEnv(); string dir = NewDir();
            env.Audio.Add("a.exe");
            var t = NewTracker(env, dir);
            TicksTo(env, t, 900); env.Audio.Clear();
            TicksTo(env, t, 1140); env.Audio.Add("a.exe");
            TicksTo(env, t, 3600); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("조용한 장면 뒤에도 활성 이어짐", 3600, Get(s.Active, "a.exe"));
            Near("PC 사용도 이어짐", 3600, s.PcUsed);

            // 전체 화면 영상 위로 입력 없이 다른 창이 90초 동안 앞에 뜸
            var env2 = NewEnv(); string dir2 = NewDir();
            IntPtr video = (IntPtr)1, popup = (IntPtr)2;
            env2.Windows[video] = "v.exe"; env2.Windows[popup] = "popup.exe"; env2.Full = true;
            var t2 = NewTracker(env2, dir2);
            TicksTo(env2, t2, 890);
            env2.Full = false; env2.FgHwnd = popup; t2.OnForeground(popup);
            TicksTo(env2, t2, 980);
            env2.Full = true; env2.FgHwnd = video; t2.OnForeground(video);
            TicksTo(env2, t2, 3600); t2.Shutdown();
            var s2 = Sum(dir2, env2.Base);
            Near("다른 창이 앞에 있던 90초만 빼고 영상에", 3510, Get(s2.Active, "v.exe"));
            Near("앞에 뜬 창", 90, Get(s2.Active, "popup.exe"));
            Near("PC 사용 이어짐", 3600, s2.PcUsed);

            // 보조 모니터 시청도 마찬가지
            var env3 = NewEnv(); string dir3 = NewDir();
            env3.Audio.Add("v.exe"); env3.Watched = "v.exe";
            var t3 = NewTracker(env3, dir3);
            env3.At(100);
            TicksTo(env3, t3, 900); env3.Audio.Clear();
            TicksTo(env3, t3, 1140); env3.Audio.Add("v.exe");
            TicksTo(env3, t3, 2000); env3.At(2000); t3.IdlePoll(); t3.Shutdown();
            Near("보조 모니터 시청 이어짐", 1900, Get(Sum(dir3, env3.Base).Active, "v.exe"));

            // 기준 시간이 지나도 소리가 돌아오지 않으면 자리 비움. 기다린 시간은 넣지 않고 마지막으로 들린 때까지만
            var env4 = NewEnv(); string dir4 = NewDir();
            env4.Audio.Add("a.exe");
            var t4 = NewTracker(env4, dir4);
            TicksTo(env4, t4, 900); env4.Audio.Clear();
            TicksTo(env4, t4, 1199);
            True("기준 시간 전에는 기다림", !t4.IsIdle);
            TicksTo(env4, t4, 1200);
            True("기준 시간이 지나면 자리 비움", t4.IsIdle);
            TicksTo(env4, t4, 3600); t4.Shutdown();
            var s4 = Sum(dir4, env4.Base);
            Near("마지막으로 들린 때까지만 활성", 900, Get(s4.Active, "a.exe"));
            Near("PC 사용도 거기까지", 900, s4.PcUsed);
        }

        // 소리를 내는 창이 여럿이면 위에 있는 창부터 고른다. 기록 제외 앱의 창이 위에 있어도 그 아래에서 보던 영상은 센다
        static void T73_WatchWithoutFrontApp()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Fg = null;                        // 작업 표시줄이 맨 앞 (앱으로 잡히지 않음)
            env.Audio.Add("v.exe"); env.Watched = "v.exe";
            env.Audio.Add("secret.exe"); env.WatchedAbove = "secret.exe";
            var t = NewTracker(env, dir);
            t.SetExcluded(new[] { "secret.exe" });
            env.At(100);                          // 마지막 입력
            TicksTo(env, t, 1000); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("마지막 입력 때부터 보던 영상에", 900, Get(s.Active, "v.exe"));
            Near("기록 제외 앱은 없음", 0, Get(s.Active, "secret.exe"));
            Near("PC 사용 이어짐", 1000, s.PcUsed);
        }
    }
}

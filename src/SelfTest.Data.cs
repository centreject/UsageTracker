using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace UsageTracker
{
    // 자체 시험: 기록 읽기·집계, 삭제·초기화, 이름·묶음·즐겨찾기, 화면 상태
    static partial class SelfTest
    {
        static void T13_UnionHourly()
        {
            var b = new DateTime(2026, 3, 10, 10, 0, 0);
            var segs = new List<RawSeg>
            {
                new RawSeg { Kind = 'R', AppId = "x.exe", Start = b, End = b.AddMinutes(10) },
                new RawSeg { Kind = 'R', AppId = "y.exe", Start = b.AddMinutes(5), End = b.AddMinutes(15) },
                new RawSeg { Kind = 'A', AppId = "x.exe", Start = b.AddMinutes(50), End = b.AddMinutes(70) },
            };
            var s = UsageReader.Summarize(segs, id => "group:g", b.Date, b.Date.AddDays(1));
            Near("묶음 실행 = 합집합 15분", 900, Get(s.Running, "group:g"));
            Near("10시대 활성", 600, s.HourlyAll[10]);
            Near("11시대 활성", 600, s.HourlyAll[11]);
            Near("시간대별 합 = 활성 합", Get(s.Active, "group:g"), s.HourlyAll[10] + s.HourlyAll[11]);
        }

        static void T14_Catalog()
        {
            string dir = NewDir();
            var c = new AppCatalog(dir);
            c.Rename("a.exe", "에이");
            c.SetHidden("c.exe", true);
            string g = c.Merge(new[] { "a.exe", "b.exe" }, "묶음");
            c.Save();
            var c2 = new AppCatalog(dir);
            True("합치기: 같은 키", c2.KeyOf("a.exe") == g && c2.KeyOf("b.exe") == g);
            True("묶음 이름", c2.DisplayName(g) == "묶음");
            True("사용자 이름 유지", c2.DisplayName("a.exe") == "에이");
            True("숨김 유지", c2.IsHidden("c.exe"));
            c2.Unmerge(g); c2.Save();
            var c3 = new AppCatalog(dir);
            True("해제: 원래 키로", c3.KeyOf("a.exe") == "a.exe" && c3.KeyOf("b.exe") == "b.exe");
            c3.Rename("a.exe", "  ");
            True("빈 이름이면 원래 이름", c3.DisplayName("a.exe") == "a.exe");
        }

        static void T16_DeleteApps()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Visible.Add("a.exe"); env.Visible.Add("b.exe");
            var t = NewTracker(env, dir);
            env.At(60); env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            env.At(120); env.Fg = "a.exe"; t.OnForeground((IntPtr)1);
            env.At(150); t.Flush();
            env.At(180); t.DeleteApps(new[] { "a.exe" });   // a 활성 중에 삭제
            env.At(240); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("a 활성은 삭제 뒤 60초만 남음", 60, Get(s.Active, "a.exe"));
            Near("a 실행도 삭제 뒤 60초만", 60, Get(s.Running, "a.exe"));
            Near("b 활성은 그대로", 60, Get(s.Active, "b.exe"));
            Near("b 실행은 그대로", 240, Get(s.Running, "b.exe"));
            Near("PC 켜짐은 그대로", 240, s.PcOn);
        }

        static void T17_ResetAll()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            env.At(100); t.Flush();
            env.At(120); t.ResetAll();
            env.At(180); t.Shutdown();
            var s = Sum(dir, env.Base);
            Near("초기화 뒤 활성 60초만", 60, Get(s.Active, "a.exe"));
            Near("초기화 뒤 PC 켜짐 60초만", 60, s.PcOn);
            Near("초기화 뒤 실행 60초만", 60, Get(s.Running, "a.exe"));
        }

        static void T18_DeleteOffline()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            env.At(120); t.Shutdown();
            int removed = DataMaintenance.DeleteApps(dir, new[] { "b.exe" });
            var s = Sum(dir, env.Base);
            True("지운 줄이 있음", removed > 0);
            Near("b 기록 없음", 0, Get(s.Active, "b.exe") + Get(s.Running, "b.exe"));
            Near("a 기록은 그대로", 60, Get(s.Active, "a.exe"));
        }

        static void T22_Daily()
        {
            var b = new DateTime(2026, 3, 10, 23, 30, 0);
            var segs = new List<RawSeg>
            {
                new RawSeg { Kind = 'A', AppId = "x.exe", Start = b, End = b.AddMinutes(30) },                  // 3/10 30분
                new RawSeg { Kind = 'A', AppId = "x.exe", Start = b.AddMinutes(30), End = b.AddMinutes(50) },   // 3/11 20분
                new RawSeg { Kind = 'A', AppId = "y.exe", Start = b.AddMinutes(50), End = b.AddMinutes(60) },   // 3/11 10분
            };
            var s = UsageReader.Summarize(segs, id => id, b.Date, b.Date.AddDays(2));
            Near("3/10 전체", 1800, s.DailyAll[b.Date]);
            Near("3/11 전체", 1800, s.DailyAll[b.Date.AddDays(1)]);
            Near("3/11 x", 1200, s.DailyActive["x.exe"][b.Date.AddDays(1)]);
        }

        static void T24_ReaderCache()
        {
            var env = NewEnv(); string dir = NewDir();
            var t = NewTracker(env, dir);
            env.At(60); t.Flush();
            var s1 = Sum(dir, env.Base);
            var s2 = Sum(dir, env.Base);   // 캐시에서
            Near("같은 파일은 같은 결과", Get(s1.Active, "a.exe"), Get(s2.Active, "a.exe"));
            System.Threading.Thread.Sleep(20);
            env.At(120); env.Fg = "b.exe"; t.OnForeground((IntPtr)1);
            env.At(180); t.Shutdown();     // 파일에 덧붙임 → 크기가 바뀌므로 다시 읽어야 한다
            var s3 = Sum(dir, env.Base);
            Near("덧붙인 뒤 a", 120, Get(s3.Active, "a.exe"));
            Near("덧붙인 뒤 b", 60, Get(s3.Active, "b.exe"));
            DataMaintenance.DeleteApps(dir, new[] { "b.exe" });   // 다시 쓰기 → 다시 읽어야 한다
            Near("삭제 뒤 b 없음", 0, Get(Sum(dir, env.Base).Active, "b.exe"));
        }

        static void T25_Favorites()
        {
            string dir = NewDir();
            // v0.7 이하 형식(즐겨찾기 열 없음)도 읽혀야 한다
            File.WriteAllText(Path.Combine(dir, "apps.tsv"), "V\t1\r\na.exe\t에이\t\t0\r\n", new UTF8Encoding(false));
            var c = new AppCatalog(dir);
            True("이전 형식: 이름 유지", c.DisplayName("a.exe") == "에이");
            True("이전 형식: 즐겨찾기 아님", !c.IsFavorite("a.exe"));
            c.SetFavorite("a.exe", true);
            c.SetFavorite("b.exe", true);
            string g = c.Merge(new[] { "c.exe", "d.exe" }, "묶음");
            c.SetFavorite(g, true);
            c.Save();
            var c2 = new AppCatalog(dir);
            True("앱 즐겨찾기 저장", c2.IsFavorite("a.exe") && c2.IsFavorite("b.exe"));
            True("묶음 즐겨찾기 저장", c2.IsFavorite(g));
            True("이름은 그대로", c2.DisplayName("a.exe") == "에이");
            c2.SetFavorite("a.exe", false); c2.Save();
            True("해제 저장", !new AppCatalog(dir).IsFavorite("a.exe"));
        }

        static void T30_UiPrefs()
        {
            string dir = NewDir();
            var p = Ui.UiPrefs.Load(dir);
            True("처음엔 위치 없음", !p.HasBounds && p.SortCol == 1 && !p.ShowRunning);   // 실행 시간 열은 기본 숨김
            p.X = 100; p.Y = 50; p.W = 900; p.H = 600; p.Maximized = true; p.Split = 420; p.Period = 2;
            p.SortCol = 0; p.SortAsc = true; p.ShowHidden = true; p.FavOnly = true; p.ShowRunning = true;
            p.Save(dir);
            var q = Ui.UiPrefs.Load(dir);
            True("저장한 값 그대로", q.HasBounds && q.X == 100 && q.Y == 50 && q.W == 900 && q.H == 600 && q.Maximized
                && q.Split == 420 && q.Period == 2 && q.SortCol == 0 && q.SortAsc && q.ShowHidden && q.FavOnly && q.ShowRunning);

            q.Dpi = 144; q.Save(dir);
            True("창 크기를 잰 배율: 적혀 있지 않으면 100%", Ui.UiPrefs.Load(NewDir()).Dpi == 96 && Ui.UiPrefs.Load(dir).Dpi == 144);

            // 목록 글자 크기: 처음 100%, 저장·읽기, 범위(80–200%)·10% 단위로 맞춤
            True("목록 글자 크기 처음 100%", Ui.UiPrefs.Load(NewDir()).ListZoom == 100);
            q.ListZoom = 150; q.Save(dir);
            True("목록 글자 크기 저장", Ui.UiPrefs.Load(dir).ListZoom == 150);
            True("목록 글자 크기 범위·단위", Ui.UiPrefs.ClampZoom(300) == 200 && Ui.UiPrefs.ClampZoom(10) == 80
                && Ui.UiPrefs.ClampZoom(124) == 120 && Ui.UiPrefs.ClampZoom(126) == 130 && Ui.UiPrefs.ClampZoom(100) == 100);
            File.WriteAllText(Path.Combine(dir, "ui.ini"), "listZoom=999\r\n");
            True("잘못 저장된 글자 크기는 범위 안으로", Ui.UiPrefs.Load(dir).ListZoom == 200);
        }

        static void T47_AppCard()
        {
            string dir = NewDir();
            var u = new UTF8Encoding(false);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 2, 1)),
                "V\t1\r\n" +
                "A\t2026-02-10 10:00:00\t2026-02-10 11:00:00\ta.exe\r\n" +
                "A\t2026-02-10 11:00:00\t2026-02-10 11:30:00\tb.exe\r\n" +
                "F\t2026-02-10 11:30:00\r\n", u);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 3, 1)),
                "V\t1\r\n" +
                "A\t2026-03-01 09:00:00\t2026-03-01 09:30:00\ta.exe\r\n" +
                "A\t2026-03-02 09:00:00\t2026-03-02 09:00:30\ta.exe\r\n" +
                "A\t2026-03-03 09:00:00\t2026-03-03 10:00:00\ta.exe\r\n" +
                "A\t2026-03-04 09:00:00\t2026-03-04 09:05:00\ta.exe\r\n" +
                "R\t2026-03-03 10:00:00\t2026-03-03 11:00:00\tcli:x.exe\r\n" +
                "R\t2026-03-03 10:30:00\t2026-03-03 11:30:00\tcli:y.exe\r\n" +
                "F\t2026-03-04 09:05:00\r\n", u);
            var now = new DateTime(2026, 3, 20, 12, 0, 0);
            var fm = UsageReader.FirstMonth(dir);
            True("가장 오래된 기록 달", fm == new DateTime(2026, 2, 1));
            var to = new DateTime(2026, 3, 21);
            Near("전체 활성 (여러 달)", 3600 + 1800 + 30 + 3600 + 300, AppSeconds(dir, new[] { "a.exe" }, 'A', fm.Value, to, now, false));
            Near("묶음 전체 활성", 3600 + 1800 + 30 + 3600 + 300 + 1800, AppSeconds(dir, new[] { "a.exe", "b.exe" }, 'A', fm.Value, to, now, false));
            Near("CLI 묶음 실행은 겹친 시간 한 번만", 5400, AppSeconds(dir, new[] { "cli:x.exe", "cli:y.exe" }, 'R', fm.Value, to, now, false));
            Near("최근 기간만", 3600 + 300, AppSeconds(dir, new[] { "a.exe" }, 'A', new DateTime(2026, 3, 3), new DateTime(2026, 3, 5), now, false));
            var onlyB = UsageReader.Read(dir, fm.Value, to, now, false, id => id == "b.exe");
            True("앱 필터로 읽기", onlyB.Count == 1 && onlyB[0].AppId == "b.exe");
            True("기록 없는 폴더", UsageReader.FirstMonth(NewDir()) == null);

            var daily = new Dictionary<DateTime, double>
            {
                { new DateTime(2026, 3, 1), 1800 }, { new DateTime(2026, 3, 2), 30 },
                { new DateTime(2026, 3, 3), 3600 }, { new DateTime(2026, 3, 4), 300 },
            };
            int streak;
            int days = UsageReader.DaysUsed(daily, new DateTime(2026, 3, 1), new DateTime(2026, 3, 8), 60, out streak);
            True("1분 이상 쓴 날 3일, 최장 연속 2일", days == 3 && streak == 2);
            days = UsageReader.DaysUsed(daily, new DateTime(2026, 3, 1), new DateTime(2026, 3, 8), 0, out streak);
            True("기준 0이면 4일 연속", days == 4 && streak == 4);
            days = UsageReader.DaysUsed(null, new DateTime(2026, 3, 1), new DateTime(2026, 3, 8), 60, out streak);
            True("기록 없으면 0일", days == 0 && streak == 0);
        }

        static void T54_MonthBoundaryLastUsed()
        {
            string dir = NewDir();
            var u = new UTF8Encoding(false);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 11, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-11-30 23:55:00\ta.exe\r\n" +
                "F\t2026-11-30 23:58:00\r\n", u);

            var decNow = new DateTime(2026, 12, 1, 0, 2, 0);
            True("새 달 파일 생성 전 전달 열린 구간은 지금 사용 중",
                UsageReader.LastUsed(dir, new[] { "a.exe" }, decNow, 'A', true) == decNow);
            True("기록기 꺼짐이면 마지막 저장 시각",
                UsageReader.LastUsed(dir, new[] { "a.exe" }, decNow, 'A', false) == new DateTime(2026, 11, 30, 23, 58, 0));

            // 새 달 파일이 생긴 뒤에는 전달의 닫히지 않은 O를 현재 사용 중으로 오인하지 않는다
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 12, 1)),
                "V\t1\r\nF\t2026-12-01 00:05:00\r\n", u);
            True("새 달 파일 존재 시 전달 미복구 O 무시",
                UsageReader.LastUsed(dir, new[] { "a.exe" }, new DateTime(2026, 12, 1, 0, 6, 0), 'A', true) == null);
        }

        static void T55_PerfStatsAndSnapshot()
        {
            // 1) UsageReader.AppStats: 1회 읽기로 전체·최근 2주·마지막 사용이 기존 개별 호출과 일치
            string dir = NewDir();
            var u = new UTF8Encoding(false);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 2, 1)),
                "V\t1\r\n" +
                "A\t2026-02-10 10:00:00\t2026-02-10 11:00:00\ta.exe\r\n" +
                "F\t2026-02-10 11:00:00\r\n", u);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 3, 1)),
                "V\t1\r\n" +
                "A\t2026-03-10 09:00:00\t2026-03-10 09:30:00\ta.exe\r\n" +
                "O\tA\t2026-03-20 11:50:00\ta.exe\r\n" +
                "F\t2026-03-20 11:55:00\r\n", u);
            var fm = UsageReader.FirstMonth(dir);
            var now = new DateTime(2026, 3, 20, 12, 0, 0);
            var recentFrom = new DateTime(2026, 3, 7);
            var tomorrow = new DateTime(2026, 3, 21);
            double all, recent; DateTime? last;
            UsageReader.AppStats(dir, new[] { "a.exe" }, 'A', fm, recentFrom, tomorrow, now, true, out all, out recent, out last);
            Near("AppStats 전체(살아 있음)", 3600 + 1800 + 600, all);
            Near("AppStats 최근 2주(살아 있음)", 1800 + 600, recent);
            True("AppStats 마지막 사용 = now", last == now);

            UsageReader.AppStats(dir, new[] { "a.exe" }, 'A', fm, recentFrom, tomorrow, now, false, out all, out recent, out last);
            Near("AppStats 전체(꺼짐)", 3600 + 1800 + 300, all);
            Near("AppStats 최근 2주(꺼짐)", 1800 + 300, recent);
            True("AppStats 마지막 사용 = 마지막 저장 시각", last == new DateTime(2026, 3, 20, 11, 55, 0));

            // 2) Summarize(collectTimeline: false): ActiveSegments는 비우고 FirstActive·LastActive·합계는 유지
            var segs = UsageReader.Read(dir, new DateTime(2026, 2, 1), tomorrow, now, false);
            var withTl = UsageReader.Summarize(segs, id => id, new DateTime(2026, 2, 1), tomorrow, true);
            var noTl = UsageReader.Summarize(segs, id => id, new DateTime(2026, 2, 1), tomorrow, false);
            True("collectTimeline=false면 ActiveSegments 비움", withTl.ActiveSegments.Count == 3 && noTl.ActiveSegments.Count == 0);
            True("FirstActive·LastActive 일치",
                noTl.FirstActive == new DateTime(2026, 2, 10, 10, 0, 0) && noTl.LastActive == new DateTime(2026, 3, 20, 11, 55, 0));
            Near("활성 합계 일치", Get(withTl.Active, "a.exe"), Get(noTl.Active, "a.exe"));

            // 3) ProcessPath 생성 시각 반환 및 스냅숏 exe 폴백
            uint selfPid = (uint)Process.GetCurrentProcess().Id;
            Dictionary<uint, string> snapExes;
            CliApps.Snapshot(out snapExes);
            True("스냅숏 전체 사전에 자기 PID 포함", snapExes.ContainsKey(selfPid));
            long createTime;
            string selfPath = AppResolver.ProcessPath(selfPid, out createTime, snapExes);
            True("자기 PID 경로·생성 시각 조회", !string.IsNullOrEmpty(selfPath) && createTime > 0);
            var fakeSnap = new Dictionary<uint, string> { { uint.MaxValue - 1, "protected.exe" } };
            long fakeCt;
            True("OpenProcess 실패 시 스냅숏 exe 폴백",
                AppResolver.ProcessPath(uint.MaxValue - 1, out fakeCt, fakeSnap) == "protected.exe" && fakeCt == 0);
        }

        static void T56_AuditRegressions()
        {
            // 1) 과거 달 미복구 O 구간이 여러 달 범위 조회·AppStats에서 now까지 유령 시간으로 번지지 않음
            string dir = NewDir();
            var u = AtomicFile.Utf8NoBom;
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 10, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-10-15 10:00:00\told.exe\r\n" +
                "F\t2026-10-15 10:05:00\r\n", u);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 11, 1)),
                "V\t1\r\n" +
                "A\t2026-11-10 09:00:00\t2026-11-10 09:30:00\tmid.exe\r\n" +
                "F\t2026-11-10 09:30:00\r\n", u);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 12, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-12-01 11:50:00\tcur.exe\r\n" +
                "F\t2026-12-01 11:55:00\r\n", u);
            var now = new DateTime(2026, 12, 1, 12, 0, 0);
            var yrSegs = UsageReader.Read(dir, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), now, true);
            var yrSum = UsageReader.Summarize(yrSegs, id => id, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), false);
            Near("과거 달 미복구 O는 해당 달 마지막 저장(5분)까지만", 300, Get(yrSum.Active, "old.exe"));
            Near("이번 달 열린 O는 now(10분)까지", 600, Get(yrSum.Active, "cur.exe"));
            double oldAll, oldRecent; DateTime? oldLast;
            UsageReader.AppStats(dir, new[] { "old.exe" }, 'A', new DateTime(2026, 10, 1),
                new DateTime(2026, 11, 18), new DateTime(2026, 12, 2), now, true, out oldAll, out oldRecent, out oldLast);
            Near("AppStats 과거 달 미복구 O 상한", 300, oldAll);
            Near("AppStats 과거 달 최근 2주 0", 0, oldRecent);
            True("AppStats 과거 달 마지막 사용은 10월 저장 시각", oldLast == new DateTime(2026, 10, 15, 10, 5, 0));

            // 2) 절전 누락 뒤 깨어나면서 OnTimeChanged가 먼저 와도 공백 시간 전체가 기록되지 않음
            var env = NewEnv(); string dir2 = NewDir();
            var tr = NewTracker(env, dir2);
            env.At(60); tr.Tick();
            env.At(600); env.WallOffset = 10;
            True("큰 공백 + 시각 변경 반영", tr.OnTimeChanged());
            env.At(660); tr.Shutdown();
            Near("시각 변경 공백은 마지막 주기+1주기(120초)+복귀 후 60초", 180, Get(Sum(dir2, env.Base).Active, "a.exe"));

            // 3) TimelineViewState: 중복 확대 무시, 정시 경계 후 홈 되돌리기, 고정 범위 스크롤 이동
            var st = new Ui.TimelineViewState();
            var day = new DateTime(2026, 12, 1);
            var s1 = new List<RawSeg> { new RawSeg { Kind = 'A', AppId = "a.exe", Start = day.AddHours(9).AddMinutes(10), End = day.AddHours(9).AddMinutes(50) } };
            st.SetData(day, s1);
            True("기본 범위는 09:00-11:00(최소 2시간)", st.HomeStart == day.AddHours(9) && st.HomeEnd == day.AddHours(11) && !st.UserZoomed && !st.CanUndo);
            True("확대 적용", st.ZoomTo(day.AddHours(9).AddMinutes(15), day.AddHours(9).AddMinutes(45)) && st.UserZoomed && st.CanUndo);
            True("같은 범위 중복 확대 무시", !st.ZoomTo(day.AddHours(9).AddMinutes(15), day.AddHours(9).AddMinutes(45)));
            var s2 = new List<RawSeg>(s1) { new RawSeg { Kind = 'A', AppId = "a.exe", Start = day.AddHours(11), End = day.AddHours(11).AddMinutes(5) } };
            st.SetData(day, s2);
            True("정시 경계 넘겨도 확대 유지 및 HomeEnd 확장", st.HomeEnd == day.AddHours(12) && st.UserZoomed);
            True("되돌리기로 확장된 전체 보기 복원", st.Undo() && !st.UserZoomed && st.ViewEnd == day.AddHours(12) && !st.CanUndo);
            st.ZoomTo(day.AddHours(9).AddMinutes(15), day.AddHours(9).AddMinutes(45));
            st.PanTo(day.AddHours(8).AddMinutes(30), day, day.AddDays(1));
            DateTime rFrom, rTo; st.ScrollRange(out rFrom, out rTo);
            True("홈 밖으로 이동 시 스크롤 범위 확장", rFrom == day.AddHours(8).AddMinutes(30) && rTo == day.AddHours(12));
            st.PanTo(day.AddHours(9).AddMinutes(20), rFrom, rTo);
            st.PanTo(day.AddHours(8).AddMinutes(30), rFrom, rTo);
            True("고정 범위로 이전 위치 복귀 가능", st.ViewStart == day.AddHours(8).AddMinutes(30));

            // 4) PeriodCalc & AppColorIndex
            DateTime wFrom, wTo;
            Ui.PeriodCalc.Range(Ui.Period.Week, new DateTime(2026, 12, 6), out wFrom, out wTo);
            True("일요일 기준 주 시작은 월요일", wFrom == new DateTime(2026, 11, 30) && wTo == new DateTime(2026, 12, 7));
            var today = new DateTime(2026, 12, 1);
            True("오늘 이후로 이동 제한", Ui.PeriodCalc.Move(Ui.Period.Day, today, 1, today) == today);
            string dir3 = NewDir();
            File.WriteAllText(Path.Combine(dir3, "appinfo.tsv"),
                "V\t1\r\na.exe\tA\t\t2026-12-01 09:00:00\r\nb.exe\tB\t\t2026-12-01 09:01:00\r\n", u);
            var cat = new AppCatalog(dir3);
            var ci = new Ui.AppColorIndex();
            var light = Ui.Theme.Light(); var dark = Ui.Theme.DarkTheme();
            var caL = ci.ColorOf("a.exe", "::hidden", cat, light, id => double.NaN);
            var cbL = ci.ColorOf("b.exe", "::hidden", cat, light, id => double.NaN);
            var caD = ci.ColorOf("a.exe", "::hidden", cat, dark, id => double.NaN);
            True("초기 두 앱은 서로 다른 팔레트 색", caL != cbL);
            True("라이트·다크 전환에도 같은 팔레트 번호",
                Array.IndexOf(light.Palette, caL) == Array.IndexOf(dark.Palette, caD) && Array.IndexOf(light.Palette, caL) >= 0);

            // 5) 빈 SmallImageList로 목록 행 높이 유지 및 핸들 생성 전 Themer 재적용
            using (var il = new System.Windows.Forms.ImageList { ImageSize = new System.Drawing.Size(16, 16) })
            using (var lv = new System.Windows.Forms.ListView { View = System.Windows.Forms.View.Details, SmallImageList = il })
            {
                lv.Columns.Add("이름", 120);
                lv.Items.Add(new System.Windows.Forms.ListViewItem("sample"));
                Ui.Themer.Apply(lv, dark);
                Ui.Themer.Apply(lv, light);
                IntPtr handle = lv.Handle;
                True("빈 SmallImageList로도 행 높이 >= 16 유지", handle != IntPtr.Zero && lv.Items[0].Bounds.Height >= 16);
                True("핸들 생성 전 테마 재적용 시 최신 라이트 배경 유지", lv.BackColor == light.Back);
            }
        }

        static void T57_RecoverIpcFlushErrorAndTimeline()
        {
            var u = AtomicFile.Utf8NoBom;

            // 1) SessionWriter.Recover: 두 월 파일에 미복구 O가 있을 때 각 파일 자신의 마지막 F로 닫는다
            string dir = NewDir();
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 11, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-11-15 10:00:00\told.exe\r\n" +
                "F\t2026-11-15 10:05:00\r\n", u);
            File.WriteAllText(SessionFormat.FileFor(dir, new DateTime(2026, 12, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-12-20 14:50:00\tcur.exe\r\n" +
                "F\t2026-12-20 15:00:00\r\n", u);
            int rec = new SessionWriter(dir).Recover(new DateTime(2026, 12, 20, 15, 5, 0));
            True("두 달 미복구 O 2건 복구", rec == 2);
            var segs = UsageReader.Read(dir, new DateTime(2026, 11, 1), new DateTime(2027, 1, 1), new DateTime(2026, 12, 20, 15, 10, 0), false);
            var sum = UsageReader.Summarize(segs, id => id, new DateTime(2026, 11, 1), new DateTime(2027, 1, 1), false);
            Near("전달 미복구 O는 전달 F(5분)까지만 복구", 300, Get(sum.Active, "old.exe"));
            Near("이번 달 미복구 O는 이번 달 F(10분)까지 복구", 600, Get(sum.Active, "cur.exe"));

            // 2) RecorderLink.ParseData: x64 상위 32비트가 채워진 dwData에도 OverflowException 없이 false
            IntPtr cdsPtr = System.Runtime.InteropServices.Marshal.AllocHGlobal(
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(RecorderLink.COPYDATASTRUCT)));
            try
            {
                var hiCds = new RecorderLink.COPYDATASTRUCT { dwData = new IntPtr(0x00007FF012345678L), cbData = 0, lpData = IntPtr.Zero };
                System.Runtime.InteropServices.Marshal.StructureToPtr(hiCds, cdsPtr, false);
                int op; string[] ids;
                bool ok = false; bool threw = false;
                try { ok = RecorderLink.ParseData(cdsPtr, out op, out ids); }
                catch { threw = true; }
                True("64비트 상위 비트 dwData 예외 없이 거부", !threw && !ok);
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(cdsPtr); }

            // 3) Tracker.Flush: 월말 자정 직후 첫 Tick 전 Flush에서 자정 분할 + 절전 공백 시에는 선분할 금지
            var env = new FakeEnv { Base = new DateTime(2026, 11, 30, 23, 59, 0) };
            string dir2 = NewDir();
            var t = NewTracker(env, dir2);
            env.At(30); t.Flush();                  // 23:59:30 (11월 파일에 O 기록)
            env.At(85); t.Flush();                  // 12월 1일 00:00:25 (첫 Tick 전 RequestFlush)
            var decNow = new DateTime(2026, 12, 1, 0, 0, 40);
            var novSegs = UsageReader.Read(dir2, new DateTime(2026, 11, 30), new DateTime(2026, 12, 1), decNow, true);
            var decSegs = UsageReader.Read(dir2, new DateTime(2026, 12, 1), new DateTime(2026, 12, 2), decNow, true);
            Near("월말 자정 전 Flush 분할: 11월 30일 60초", 60, Get(UsageReader.Summarize(novSegs, id => id, new DateTime(2026, 11, 30), new DateTime(2026, 12, 1)).Active, "a.exe"));
            Near("월말 자정 직후 Flush 분할: 12월 1일 40초(now 연장)", 40, Get(UsageReader.Summarize(decSegs, id => id, new DateTime(2026, 12, 1), new DateTime(2026, 12, 2)).Active, "a.exe"));
            env.At(120); t.Shutdown();

            var envGap = new FakeEnv { Base = new DateTime(2026, 11, 30, 22, 0, 0) };
            string dirGap = NewDir();
            var tGap = NewTracker(envGap, dirGap);
            envGap.At(60); tGap.Tick();             // 22:01:00 정상 Tick
            envGap.At(3 * 3600); tGap.Flush();      // 3시간 공백 뒤 Tick 전 Flush → 자정 선분할하면 안 됨
            tGap.Tick();                            // 공백 절단(22:02:00)
            envGap.At(3 * 3600 + 60); tGap.Shutdown();
            Near("자정 넘긴 절전 공백 중 Flush가 2시간을 채우지 않음", 120, Get(Sum(dirGap, envGap.Base).Active, "a.exe"));

            // 4) ErrorLog: [recover]는 Count를 올리지 않고, 실제 오류만 Count 증가
            string dirErr = NewDir();
            ErrorLog.Init(dirErr);
            int beforeCount = ErrorLog.Count;
            ErrorLog.Write("recover", new Exception("info recover"));
            True("recover 기록은 오류 수 미증가", ErrorLog.Count == beforeCount);
            ErrorLog.Write("selftest-err", new Exception("real error"));
            True("실제 오류는 오류 수 증가", ErrorLog.Count == beforeCount + 1);

            // 5) TimelineControl.FillRounded 좁은/빈 사각형 방어 & 잔류 downAt 유령 드래그 차단
            bool arcThrew = false;
            using (var bmp = new System.Drawing.Bitmap(20, 20))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.Blue))
            {
                try
                {
                    Ui.TimelineControl.FillRounded(g, b, new System.Drawing.RectangleF(0, 0, 0, 10), 4);
                    Ui.TimelineControl.FillRounded(g, b, new System.Drawing.RectangleF(0, 0, 2, 2), 10);
                    Ui.TimelineControl.FillRounded(g, b, new System.Drawing.RectangleF(0, 0, 10, 10), 0);
                }
                catch { arcThrew = true; }
            }
            True("FillRounded 좁은·빈·반지름0 사각형 예외 없음", !arcThrew);

            using (var tl = new TestTimeline { Width = 400 })
            {
                var day = new DateTime(2026, 12, 1);
                tl.SetData(day, new List<RawSeg> { new RawSeg { Kind = 'A', AppId = "a.exe", Start = day.AddHours(9), End = day.AddHours(12) } }, k => k);
                // 1) 바 위 한 번 클릭(downAt 저장 후 up) → 2) 바깥에서 좌클릭 유지 상태로 진입(Down 없이 Move+Up)
                tl.Down(100, 20); tl.Up(100, 20);
                tl.MoveLeft(250, 20); tl.Up(250, 20);
                True("이전 클릭 좌표 잔류로 인한 유령 드래그 확대 없음", !tl.CanUndo);

                // 3) 드래그 도중 캡처 상실 시 드래그 취소
                tl.Down(100, 20); tl.MoveLeft(250, 20); tl.LoseCapture(); tl.Up(250, 20);
                True("캡처 상실 시 드래그 취소", !tl.CanUndo);

                // 4) 정상 바 드래그는 확대 동작 (위 두 검증이 공허하지 않음을 확인)
                tl.Down(100, 20); tl.MoveLeft(250, 20); tl.Up(250, 20);
                True("정상 바 드래그 확대 동작", tl.CanUndo);
            }
        }

        static void T58_TimelineZoomUndoHome()
        {
            var day = new DateTime(2026, 12, 1);
            var segs = new List<RawSeg>
            {
                new RawSeg { Kind = 'A', AppId = "a.exe", Start = day.AddHours(9).AddMinutes(10), End = day.AddHours(17).AddMinutes(50) }
            };

            // 1) 휠 확대 단독 및 휠 확대 → 구간 확대 → 되돌리기 반복 시 홈 복귀
            var st = new Ui.TimelineViewState();
            st.SetData(day, segs);
            st.ZoomAround(day.AddHours(12), 0.7);
            st.ZoomAround(day.AddHours(12), 0.7);   // 연속 휠은 스택을 도배하지 않음
            True("휠 확대 시 홈이 스택에 1회 기록됨", st.UserZoomed && st.CanUndo);
            True("휠 확대 후 되돌리기 1회로 홈 복귀", st.Undo() && !st.UserZoomed && !st.CanUndo && st.ViewStart == st.HomeStart && st.ViewEnd == st.HomeEnd);

            st.ZoomAround(day.AddHours(12), 0.7);
            var afterWheelStart = st.ViewStart;
            var afterWheelEnd = st.ViewEnd;
            True("휠 확대 뒤 구간 확대 적용", st.ZoomTo(day.AddHours(11), day.AddHours(13)));
            True("첫 되돌리기로 휠 확대 상태 복귀", st.Undo() && st.UserZoomed && st.ViewStart == afterWheelStart && st.ViewEnd == afterWheelEnd && st.CanUndo);
            True("둘째 되돌리기로 처음 상태(홈) 복귀", st.Undo() && !st.UserZoomed && !st.CanUndo && st.ViewStart == st.HomeStart && st.ViewEnd == st.HomeEnd);

            // 2) 휠 확대 중 정시 경계를 넘겨 HomeEnd가 확장돼도 되돌리기로 새 홈 복귀
            st.ZoomAround(day.AddHours(12), 0.7);
            var segsLater = new List<RawSeg>(segs)
            {
                new RawSeg { Kind = 'A', AppId = "a.exe", Start = day.AddHours(18).AddMinutes(5), End = day.AddHours(18).AddMinutes(20) }
            };
            st.SetData(day, segsLater);
            True("휠 확대 중 정시 경계 후 되돌리기로 확장된 홈 복원",
                st.Undo() && !st.UserZoomed && !st.CanUndo && st.ViewEnd == day.AddHours(19));

            // 3) 범위 변화 없는 휠 축소(빈 날 24시간) 및 24시간 홈에서 휠 확대→축소 복귀 시 홈 상태 정리
            var emptySt = new Ui.TimelineViewState();
            emptySt.SetData(day, new List<RawSeg>());
            emptySt.ZoomAround(day.AddHours(12), 1 / 0.7);
            True("변화 없는 휠 축소는 확대·되돌리기 스택 미변경", !emptySt.UserZoomed && !emptySt.CanUndo);
            emptySt.ZoomAround(day.AddHours(12), 0.7);
            True("24시간 홈에서 휠 확대 시 확대·되돌리기 활성", emptySt.UserZoomed && emptySt.CanUndo);
            emptySt.ZoomAround(day.AddHours(12), 1 / 0.7);
            True("24시간 홈으로 휠 축소 복귀 시 UserZoomed·무의미한 홈 스택 정리",
                !emptySt.UserZoomed && !emptySt.CanUndo && emptySt.ViewStart == emptySt.HomeStart && emptySt.ViewEnd == emptySt.HomeEnd);

            // 4) 연속 확대 25회(스택 상한 20 초과) 뒤 끝까지 되돌려도 반드시 홈 복귀
            st.SetData(day, segs);
            for (int i = 0; i < 25; i++)
                st.ZoomTo(day.AddHours(9).AddMinutes(i * 5), day.AddHours(17).AddMinutes(-i * 5));
            int steps = 0;
            while (st.Undo()) steps++;
            True("25회 연속 확대 후 되돌리기 20회로 홈 복귀",
                steps == 20 && !st.UserZoomed && !st.CanUndo && st.ViewStart == st.HomeStart && st.ViewEnd == st.HomeEnd);

            // 5) 확대 ↔ 전체 보기(ResetView) 반복 뒤 끝까지 되돌려도 홈에서 종료(확대에 갇히지 않음)
            var stReset = new Ui.TimelineViewState();
            stReset.SetData(day, segs);
            for (int i = 0; i < 10; i++)
            {
                stReset.ZoomTo(day.AddHours(10).AddMinutes(i * 3), day.AddHours(12).AddMinutes(i * 3));
                stReset.ResetView();
            }
            stReset.ZoomTo(day.AddHours(11), day.AddHours(13));   // 21번째 푸시로 바닥 홈이 밀려나던 경계
            int resetUndoSteps = 0;
            int homeSteps = 0;
            bool prevHome = !stReset.UserZoomed;
            bool dupHome = false;
            while (stReset.Undo())
            {
                resetUndoSteps++;
                bool nowHome = !stReset.UserZoomed;
                if (nowHome) homeSteps++;
                if (prevHome && nowHome) dupHome = true;
                prevHome = nowHome;
            }
            True("확대↔전체보기 21회 경계 후 되돌리기 끝까지 수행 시 홈 종료 및 중복 홈 없음",
                resetUndoSteps > 0 && homeSteps > 0 && !dupHome && !stReset.UserZoomed && !stReset.CanUndo
                && stReset.ViewStart == stReset.HomeStart && stReset.ViewEnd == stReset.HomeEnd);

            // 6) TimelineControl 휠 확대 시 UndoChanged 이벤트가 발화해 되돌리기 버튼이 활성화됨
            using (var tl = new TestTimeline { Width = 400 })
            {
                int undoEvents = 0;
                tl.UndoChanged += () => undoEvents++;
                tl.SetData(day, segs, k => k);
                tl.Wheel(200, 20, 120);
                True("휠 첫 확대 시 UndoChanged 1회 발화 및 CanUndo 활성", undoEvents == 1 && tl.CanUndo);
                tl.Wheel(200, 20, 120);
                True("연속 휠 확대는 UndoChanged 추가 발화 없음", undoEvents == 1 && tl.CanUndo);
                True("컨트롤 Undo로 홈 복귀 및 UndoChanged 발화", tl.Undo() && undoEvents == 2 && !tl.CanUndo);
            }
        }

        static void T59_HighAuditRegressions()
        {
            var u = AtomicFile.Utf8NoBom;

            // 1) UsageReader.Read: 연 보기(1-11월) 및 월 경계 주 보기에서도 현재 열린 구간(O)을 now까지 연장하고 미래 달 무시
            string dir1 = NewDir();
            File.WriteAllText(SessionFormat.FileFor(dir1, new DateTime(2026, 6, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-06-15 11:50:00\ta.exe\r\n" +
                "F\t2026-06-15 11:55:00\r\n", u);
            File.WriteAllText(SessionFormat.FileFor(dir1, new DateTime(2026, 8, 1)),
                "V\t1\r\n" +
                "A\t2026-08-01 10:00:00\t2026-08-01 11:00:00\tfuture.exe\r\n" +
                "F\t2026-08-01 11:00:00\r\n", u);
            var juneNow = new DateTime(2026, 6, 15, 12, 0, 0);
            var yrSegs = UsageReader.Read(dir1, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), juneNow, true);
            var yrSum = UsageReader.Summarize(yrSegs, id => id, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), false);
            Near("연 보기(6월) 현재 열린 구간은 now까지 10분 연장", 600, Get(yrSum.Active, "a.exe"));
            Near("연 보기 미래 달 파일 무시", 0, Get(yrSum.Active, "future.exe"));

            string dirWeek = NewDir();
            File.WriteAllText(SessionFormat.FileFor(dirWeek, new DateTime(2026, 6, 1)),
                "V\t1\r\n" +
                "O\tA\t2026-06-29 11:50:00\ta.exe\r\n" +
                "F\t2026-06-29 11:55:00\r\n", u);
            var wkNow = new DateTime(2026, 6, 29, 12, 0, 0);
            var wkSegs = UsageReader.Read(dirWeek, new DateTime(2026, 6, 29), new DateTime(2026, 7, 6), wkNow, true);
            var wkSum = UsageReader.Summarize(wkSegs, id => id, new DateTime(2026, 6, 29), new DateTime(2026, 7, 6), false);
            Near("월 경계 주 보기 현재 열린 구간도 now까지 10분 연장", 600, Get(wkSum.Active, "a.exe"));

            // 2) DST 회귀·시계 되돌림 후 파일 순서 F 적용 및 잘못된 종류 O 무한 복구 차단
            string dir2 = NewDir();
            File.WriteAllText(SessionFormat.FileFor(dir2, new DateTime(2026, 11, 1)),
                "V\t1\r\n" +
                "F\t2026-11-01 01:55:00\r\n" +
                "O\tA\t2026-11-01 01:00:00\ta.exe\r\n" +
                "O\tX\t2026-11-01 01:00:00\tbad.exe\r\n" +
                "F\t2026-11-01 01:05:00\r\n", u);
            var dstNow = new DateTime(2026, 11, 1, 1, 10, 0);
            var dstSegs = UsageReader.Read(dir2, new DateTime(2026, 11, 1), new DateTime(2026, 11, 2), dstNow, false);
            var dstSum = UsageReader.Summarize(dstSegs, id => id, new DateTime(2026, 11, 1), new DateTime(2026, 11, 2), false);
            Near("DST 회귀 전 큰 F를 무시하고 O 뒤의 F(5분)만 인정", 300, Get(dstSum.Active, "a.exe"));
            var sw2 = new SessionWriter(dir2);
            True("잘못된 종류 O 무시 및 유효 O 1건만 복구", sw2.Recover(dstNow) == 1);
            True("복구 재실행 시 무한 복구 없음", sw2.Recover(dstNow) == 0);
            var dstAfter = Sum(dir2, new DateTime(2026, 11, 1));
            Near("복구 후에도 DST 회귀 유령 시간 없이 5분만 기록", 300, Get(dstAfter.Active, "a.exe"));

            string dirClock = NewDir();
            File.WriteAllText(SessionFormat.FileFor(dirClock, new DateTime(2026, 12, 1)),
                "V\t1\r\n" +
                "F\t2026-12-20 15:02:00\r\n" +
                "O\tA\t2026-12-01 09:00:00\ta.exe\r\n" +
                "F\t2026-12-01 09:05:00\r\n", u);
            var swClock = new SessionWriter(dirClock);
            True("시계 되돌림 뒤 복구 1건", swClock.Recover(new DateTime(2026, 12, 1, 9, 10, 0)) == 1);
            Near("시계 되돌림 전 미래 F로 19일 유령 기록이 생기지 않음", 300, Get(Sum(dirClock, new DateTime(2026, 12, 1)).Active, "a.exe"));

            // 3) 모던 스탠바이 복귀 직후 사용 시간 보존 및 절전 알림 누락 뒤 비-Tick 이벤트 공백 절단
            var envMs = NewEnv(); string dirMs = NewDir();
            var tMs = NewTracker(envMs, dirMs);
            envMs.At(60); tMs.Tick();
            tMs.SetDisplayOff(true);
            envMs.At(36060); tMs.SetDisplayOff(false);   // 10시간 모던 스탠바이 후 복귀
            envMs.At(36090); tMs.Tick();                 // 복귀 30초 뒤 첫 Tick: 복귀 후 구간을 지우면 안 됨
            envMs.At(36120); tMs.Shutdown();
            var sMs = Sum(dirMs, envMs.Base);
            Near("모던 스탠바이 복귀 후 60초가 통째로 보존됨(이전 60초+복귀 60초)", 120, Get(sMs.Active, "a.exe"));
            Near("모던 스탠바이 10시간 PC 켜짐 공백 절단(120초+복귀 60초)", 180, sMs.PcOn);

            var envGap = NewEnv(); string dirGap = NewDir();
            var tGap = NewTracker(envGap, dirGap);
            envGap.At(60); tGap.Tick();
            envGap.At(7260); envGap.Fg = "b.exe"; tGap.OnForeground((IntPtr)2);   // Tick 전 창 전환
            envGap.At(7320); tGap.Shutdown();
            var sGap = Sum(dirGap, envGap.Base);
            Near("절전 알림 누락 후 Tick 전 창 전환 시에도 공백 절단(120초)", 120, Get(sGap.Active, "a.exe"));
            Near("전환 후 b.exe 정상 기록(60초)", 60, Get(sGap.Active, "b.exe"));

            // 4) 일시정지 중 앱 판별(appinfo 누수) 차단 및 보조 모니터 watchApp 누수 차단
            var envP = NewEnv(); string dirP = NewDir();
            envP.Fg = "a.exe";
            var tP = NewTracker(envP, dirP);
            envP.At(60); tP.Tick();
            tP.SetPause(15);
            envP.Fg = "secret.exe"; tP.OnForeground((IntPtr)2);
            envP.Audio.Add("v.exe"); envP.Watched = "v.exe";
            TicksTo(envP, tP, 480);   // 일시정지 중 무입력 420초 → 자리 비움 진입, watchApp은 설정되지 않아야 함
            True("일시정지 중 무입력으로 자리 비움 진입(watchApp 미설정)", tP.IsIdle);
            envP.Audio.Clear(); envP.Watched = null; envP.Fg = "a.exe";
            envP.At(500); tP.IdlePoll();
            tP.SetPause(0);
            envP.At(560); tP.Shutdown();
            var sP = Sum(dirP, envP.Base);
            Near("일시정지 중 연 secret.exe 기록 없음", 0, Get(sP.Active, "secret.exe"));
            Near("일시정지 중 보조 모니터 v.exe 재개 후 누수 없음", 0, Get(sP.Active, "v.exe"));

            // 5) --data= 경로 정규화·끝 역슬래시 인자 따옴표 이스케이프
            True("끝 역슬래시 정규화", Program.NormalizeDataDir(@"C:\temp\ut\") == @"C:\temp\ut");
            True("드라이브 루트 유지", Program.NormalizeDataDir(@"C:\") == @"C:\");
            True("드라이브 루트 인자 따옴표 이스케이프", Program.QuoteArg(@"--data=C:\") == "\"--data=C:\\\\\"");
            True("끝 역슬래시 인자 따옴표 이스케이프", Program.QuoteArg(@"--data=C:\ut\") == "\"--data=C:\\ut\\\\\"");
            True("일반 경로 인자 따옴표", Program.QuoteArg(@"--data=C:\ut") == "\"--data=C:\\ut\"");

            // 6) UpdateState: 실패 재시도 시각(RetryAfter)이 LastCheck를 오염시키지 않음
            string dirUpd = NewDir();
            var st1 = UpdateState.Load(dirUpd);
            var t0 = new DateTime(2026, 12, 1, 10, 0, 0);
            st1.RetryAfter = t0.AddDays(1);
            st1.Save();
            var st2 = UpdateState.Load(dirUpd);
            True("실패 재시도 저장 시 LastCheck는 미기록(MinValue) 유지", st2.LastCheck == DateTime.MinValue);
            True("NextCheck는 RetryAfter 반영", st2.NextCheck == t0.AddDays(1));
            st2.LastCheck = t0;
            st2.Save();
            var st3 = UpdateState.Load(dirUpd);
            True("정상 LastCheck가 있으면 7일 주기 우선", st3.NextCheck == t0.AddDays(7));
        }

        static void T60_InstallInfo()
        {
            // 설치 위치(InstallLocation, 끝에 \) 비교: 대소문자·끝 역슬래시 차이는 같은 폴더로 본다
            True("설치 위치와 exe 폴더 같음", InstallInfo.SameDir(@"C:\Users\u\AppData\Local\Programs\UsageTracker\",
                @"c:\users\u\appdata\local\programs\usagetracker\UsageTracker.exe"));
            True("다른 폴더(다운로드)는 설치본 아님", !InstallInfo.SameDir(@"C:\Users\u\AppData\Local\Programs\UsageTracker\",
                @"C:\Users\u\Downloads\UsageTracker.exe"));
            True("하위 폴더는 같은 폴더 아님", !InstallInfo.SameDir(@"C:\Apps\UsageTracker\", @"C:\Apps\UsageTracker\old\UsageTracker.exe"));
            True("설치 위치 없음", !InstallInfo.SameDir(null, @"C:\Apps\UsageTracker.exe") && !InstallInfo.SameDir("", @"C:\Apps\UsageTracker.exe"));
            // 제거 명령(UninstallString)에서 실행 파일 경로만 꺼낸다
            True("따옴표 제거 명령", InstallInfo.Unquote("\"C:\\A B\\unins000.exe\"") == @"C:\A B\unins000.exe");
            True("따옴표 뒤 인자", InstallInfo.Unquote("\"C:\\A\\unins000.exe\" /SILENT") == @"C:\A\unins000.exe");
            True("따옴표 없는 명령", InstallInfo.Unquote(@" C:\A\unins000.exe ") == @"C:\A\unins000.exe");
            True("빈 명령", InstallInfo.Unquote(null) == null && InstallInfo.Unquote("\"") == null);

            // 모달 대화상자가 열려 있는 소유자 창도 CloseProcessWindows가 모달→소유자 순으로 닫는다
            bool modalClosed = false, ownerClosed = false, timedOut = false;
            int closePasses = 0;
            uint selfPid = (uint)Process.GetCurrentProcess().Id;
            using (var owner = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Left = -3000, Top = -3000, Width = 80, Height = 80, Opacity = 0 })
            using (var modal = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Left = -3000, Top = -3000, Width = 80, Height = 80, Opacity = 0 })
            using (var timer = new System.Windows.Forms.Timer { Interval = 50 })
            {
                modal.FormClosed += (s, e) => { if (!timedOut) modalClosed = true; };
                owner.FormClosed += (s, e) => { timer.Stop(); if (!timedOut) ownerClosed = true; };
                timer.Tick += (s, e) =>
                {
                    closePasses++;
                    if (closePasses > 20)
                    {
                        timedOut = true;
                        timer.Stop();
                        if (!modal.IsDisposed) modal.Close();
                        if (!owner.IsDisposed) owner.Close();
                        return;
                    }
                    InstallInfo.CloseProcessWindows(selfPid);
                };
                modal.Shown += (s, e) => timer.Start();
                owner.Shown += (s, e) => modal.ShowDialog(owner);
                System.Windows.Forms.Application.Run(owner);
            }
            True("모달 대화상자가 열려 있어도 CloseProcessWindows로 모달·소유자 창 모두 종료", !timedOut && modalClosed && ownerClosed);
        }

        static void T61_Pre100Polish()
        {
            // 1) AudioMemory: 삭제(Forget)·전체 초기화(Clear) 시 닫힌 소리 앱 기억 즉시 제거
            var am = new AudioMemory(Clock.MsToTs(150 * 1000));
            var s0 = am.Update(new[] { "a.exe", "b.exe" }, 0);
            True("소리 기억 초기 등록", s0.Contains("a.exe") && s0.Contains("b.exe"));
            am.Forget(new[] { "a.exe" });
            var s1 = am.Update(new string[0], Clock.MsToTs(30 * 1000));
            True("Forget한 앱은 제거되고 나머지 유지", !s1.Contains("a.exe") && s1.Contains("b.exe"));
            am.Clear();
            var s2 = am.Update(new string[0], Clock.MsToTs(31 * 1000));
            True("Clear 후 소리 기억 비어 있음", s2.Count == 0);

            // 2) AtomicFile.WriteAllText: 다른 핸들이 ReadLinesShared로 읽는 도중에도 MoveFileEx 교체 성공
            string dir = NewDir();
            string file = Path.Combine(dir, "concurrent.tsv");
            AtomicFile.WriteAllText(file, "line1\r\nline2\r\n");
            bool writeOk = false;
            string firstLine = null, secondLine = null;
            using (var en = AtomicFile.ReadLinesShared(file).GetEnumerator())
            {
                if (en.MoveNext()) firstLine = en.Current;
                AtomicFile.WriteAllText(file, "replaced\r\n");
                writeOk = true;
                if (en.MoveNext()) secondLine = en.Current;
            }
            True("공유 읽기 도중 AtomicFile.WriteAllText 성공 및 기존 리더 정상 종료",
                writeOk && firstLine == "line1" && secondLine == "line2");
            var after = AtomicFile.ReadAllLinesShared(file);
            True("교체 후 새 내용 반영", after.Count == 1 && after[0] == "replaced");

            // 3) HourlyChart: SetBars 직후 OnMouseMove 없이 바로 클릭해도 막대 좌표로 클릭 인식
            int clickedHour = -1;
            using (var hc = new TestHourlyChart { Width = 300, Height = 120, BarsClickable = true })
            {
                hc.BarClicked += h => clickedHour = h;
                var vals = new double[24];
                vals[12] = 1800;
                hc.SetData(vals, "test", System.Drawing.Color.SteelBlue);
                hc.ClickAt(160, 60);
            }
            True("SetBars 직후 마우스 이동 없이 클릭해도 막대 인식", clickedHour >= 0 && clickedHour < 24);

            // 4) PeriodCalc.FormatEdge: 시간 구분자가 '.'인 로캘(fi-FI)에서도 ':' 유지
            var prevCulture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fi-FI");
                var t = new DateTime(2026, 12, 1, 9, 5, 0);
                True("일 보기 FormatEdge 로캘 무관 HH:mm", Ui.PeriodCalc.FormatEdge(t, t.Date, true) == "09:05");
                True("다일 보기 FormatEdge 로캘 무관 M월 d일 HH:mm", Ui.PeriodCalc.FormatEdge(t, t.Date, false) == "12월 1일 09:05");
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = prevCulture;
            }
        }

        static string Pixels(System.Drawing.Image img)
        {
            if (img == null) return null;
            using (var b = new System.Drawing.Bitmap(img))
            {
                var sb = new StringBuilder(b.Width + "x" + b.Height);
                for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) sb.Append(',').Append(b.GetPixel(x, y).ToArgb());
                return sb.ToString();
            }
        }

        /// <summary>한 번 꺼낸 아이콘은 다음부터 exe를 열지 않고 쓴다 (열 때마다 백신이 파일을 검사해 통계 창이 몇 초씩 늦었다).</summary>
        static void T74_IconStore()
        {
            string dir = NewDir(), file = Path.Combine(dir, Ui.IconStore.FileName), exe = Path.Combine(dir, "a.exe");
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string other = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            File.Copy(self, exe);
            string want, changed;
            using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(exe)) want = Pixels(ico.ToBitmap());
            using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(other)) changed = Pixels(ico.ToBitmap());
            True("시험에 쓸 두 아이콘이 다르다", want != changed);

            var store = new Ui.IconStore(dir);
            True("처음에는 exe에서 꺼낸다", Pixels(store.Get(exe)) == want);
            store.Save(new[] { exe });
            using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.None))   // 아무도 열 수 없게 잠근다
                True("다음 실행에서는 exe를 열지 않고 같은 그림", Pixels(new Ui.IconStore(dir).Get(exe)) == want);

            var written = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
            store = new Ui.IconStore(dir);
            store.Get(exe); store.Save(new[] { exe });
            True("바뀐 것이 없으면 다시 쓰지 않는다", File.Exists(file) && File.GetLastWriteTimeUtc(file) == written);

            File.Copy(other, exe, true);
            store = new Ui.IconStore(dir);
            True("exe가 바뀌면 다시 꺼낸다", Pixels(store.Get(exe)) == changed);
            True("exe가 없으면 null", store.Get(Path.Combine(dir, "none.exe")) == null);
            store.Save(new string[0]);
            True("목록에 없는 앱은 남기지 않는다", File.Exists(file) && new FileInfo(file).Length == 0);

            File.WriteAllText(file, exe + "\t1\t2\t!!!\r\n쓰다 만 줄");
            True("깨진 파일이면 다시 꺼낸다", Pixels(new Ui.IconStore(dir).Get(exe)) == changed);
            DataMaintenance.ResetAll(dir);
            True("기록을 초기화하면 아이콘 파일도 지운다", !File.Exists(file));
        }

        /// <summary>처음 한 번은 모든 앱의 아이콘을 꺼내야 하므로 여러 개를 동시에 한다. 끝나는 순서가 달라도 앱 색은 같아야 한다.</summary>
        static void T75_ColorsInParallel()
        {
            string dir = NewDir();
            var sb = new StringBuilder("V\t1\r\n");
            for (int i = 0; i < 40; i++) sb.Append("app" + i + ".exe\tApp" + i + "\t\t2026-12-01 09:" + i.ToString("00") + ":00\r\n");
            File.WriteAllText(Path.Combine(dir, "appinfo.tsv"), sb.ToString(), AtomicFile.Utf8NoBom);
            var cat = new AppCatalog(dir);
            var theme = Ui.Theme.Light();
            Func<string, int> number = id => int.Parse(id.Substring(3, id.Length - 7));
            Func<string, double> hue = id => number(id) % 7 == 0 ? double.NaN : number(id) * 53 % 360;
            int running = 0, most = 0;
            object gate = new object();
            Func<string, double> slow = id =>
            {
                lock (gate) most = Math.Max(most, ++running);
                System.Threading.Thread.Sleep(5 + number(id) * 7 % 20);
                lock (gate) running--;
                return hue(id);
            };
            var a = new Ui.AppColorIndex(); var b = new Ui.AppColorIndex();
            bool same = true;
            foreach (var id in cat.Info.Keys) same &= a.ColorOf(id, "::hidden", cat, theme, slow) == b.ColorOf(id, "::hidden", cat, theme, hue);
            True("아이콘 색을 여러 개 동시에 구한다 (동시에 " + most + "개)", most > 1 || Environment.ProcessorCount == 1);
            True("끝나는 순서와 상관없이 앱 색이 같다", same && cat.Info.Count == 40);
        }

        /// <summary>기록 줄을 칸으로 나누지 않고 바로 읽는 길이 원래 방식(Split + TryParseExact)과 똑같이 판정하는지. 절반은 한 글자를 망가뜨린다.</summary>
        static void T76_FastLineReading()
        {
            var rnd = new Random(76);
            Func<string, DateTime?> slow = x =>
            {
                DateTime t;
                return DateTime.TryParseExact(x, SessionFormat.TimeFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) ? t : (DateTime?)null;
            };
            Func<string> time = () => SessionFormat.FormatTime(new DateTime(2024, 1, 1).AddSeconds(rnd.Next(200000000)));
            const string junk = "0123456789 -:\tARPUOF가";
            int lines = 0, times = 0, read = 0;
            for (int i = 0; i < 20000; i++)
            {
                string line = "AARRPUOF"[rnd.Next(8)] + "\t" + time() + "\t" + time() + "\tapp" + rnd.Next(50) + ".exe";
                if (i % 2 == 1)
                {
                    int at = rnd.Next(line.Length), how = rnd.Next(4);
                    line = how == 0 ? line.Remove(at, 1) : how == 1 ? line.Insert(at, junk[rnd.Next(junk.Length)].ToString())
                        : how == 2 ? line.Substring(0, at) : line.Substring(0, at) + junk[rnd.Next(junk.Length)] + line.Substring(at + 1);
                }
                var p = line.Split('\t');
                foreach (var part in p)
                {
                    DateTime t; var want = slow(part);
                    if (SessionFormat.TryParseTime(part, out t) != want.HasValue || (want.HasValue && t != want.Value)) times++;
                }
                bool closed = p.Length == 4 && p[0].Length == 1 && "ARPU".IndexOf(p[0][0]) >= 0 && slow(p[1]).HasValue && slow(p[2]).HasValue;
                char kind; DateTime start, end; string app;
                bool got = SessionFormat.TryReadClosed(line, out kind, out start, out end, out app);
                if (got) read++;
                if (got != closed || (got && (kind != p[0][0] || start != slow(p[1]) || end != slow(p[2]) || app != p[3]))) lines++;
            }
            True("시각 판정이 같다 (다른 것 " + times + "개)", times == 0);
            True("줄 판정과 값이 같다 (다른 것 " + lines + "개, 읽은 줄 " + read + "개)", lines == 0 && read > 5000);
        }

        /// <summary>앱 이름의 &amp;가 단축키 표시로 읽혀 사라지지 않는지, 저장에 실패하면 알리는지.</summary>
        static void T77_AmpersandAndSaveFailure()
        {
            True("트레이 메뉴 글자의 & 두 번", Tray.MenuText("기록 중: A & B") == "기록 중: A && B");
            using (var d = new Ui.NameDialog(Ui.Theme.Light(), "이름 바꾸기", "표시할 이름", "x", "A & B"))
            {
                System.Windows.Forms.Label found = null;
                Action<System.Windows.Forms.Control> look = null;
                look = c => { var l = c as System.Windows.Forms.Label; if (l != null && l.Text.Contains("A & B")) found = l; foreach (System.Windows.Forms.Control k in c.Controls) look(k); };
                look(d);
                True("이름 창의 원래 이름에 &가 보인다", found != null && !found.UseMnemonic);
            }

            string told = null;
            True("저장에 성공하면 알리지 않는다", Ui.SafeSave.Run(() => { }, m => told = m) && told == null);
            string dir = NewDir();
            File.WriteAllText(Path.Combine(dir, "settings.ini"), "idleMinutes=5\r\n");
            var settings = new Settings(dir);
            using (new FileStream(Path.Combine(dir, "settings.ini"), FileMode.Open, FileAccess.Read, FileShare.None))   // 다른 프로그램이 잡고 있다
                True("저장에 실패하면 false와 이유", !Ui.SafeSave.Run(settings.Save, m => told = m) && told != null && told.Contains("settings.ini"));
        }

        sealed class TestHourlyChart : Ui.HourlyChart
        {
            public void ClickAt(int x, int y) { OnMouseClick(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, x, y, 0)); }
        }

        sealed class TestTimeline : Ui.TimelineControl
        {
            public void Down(int x, int y) { OnMouseDown(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, x, y, 0)); }
            public void MoveLeft(int x, int y) { OnMouseMove(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 0, x, y, 0)); }
            public void Up(int x, int y) { OnMouseUp(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, x, y, 0)); }
            public void Wheel(int x, int y, int delta) { OnMouseWheel(new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.None, 0, x, y, delta)); }
            public void LoseCapture() { OnMouseCaptureChanged(EventArgs.Empty); }
        }
    }
}

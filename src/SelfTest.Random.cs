using System;
using System.Collections.Generic;
using System.IO;

namespace UsageTracker
{
    // 자체 시험: 무작위 사용. 손으로 만든 시험이 놓치는 순서(알림 없이 자고 깬 직후 주기 작업보다 먼저 온 입력 확인 등)를 찾는다
    static partial class SelfTest
    {
        static void T71_RandomUsage()
        {
            var seeds = new List<int> { 72, 107, 235, 274, 394, 1118, 1120, 1204, 1271, 1299,   // 1.0.1에서 어긋났던 시드
                7972 };   // 보류 중 저장한 뒤 비정상 종료 (T63의 6)
            for (int s = 1; s <= 20; s++) seeds.Add(s);
            RandomUsages(seeds);
        }

        /// <summary>"5001-6000"처럼 시드를 넓혀 돌린다. Tracker나 SessionWriter를 고친 뒤에 (1,000개에 약 45초).</summary>
        static void RandomRange(string range) { RandomUsages(Seeds(range)); }

        static List<int> Seeds(string range)
        {
            var p = range.Split('-');
            var seeds = new List<int>();
            for (int s = int.Parse(p[0]); s <= int.Parse(p[p.Length - 1]); s++) seeds.Add(s);
            return seeds;
        }

        static void RandomUsages(List<int> seeds)
        {
            var bad = new List<string>();
            foreach (int seed in seeds) RandomUsage(seed, seed % 2 == 0, bad);
            True("어긋난 기록 " + bad.Count + "건: " + string.Join(" / ", bad), bad.Count == 0);
        }

        /// <summary>
        /// 입력·창 바뀜·소리·전체 화면·시청·잠금·화면 꺼짐·절전·일시정지·기록 제외·저장·비정상 종료를 섞어 1–2시간을 보낸 뒤,
        /// 남은 기록이 늘 지켜야 할 것을 확인한다. 타이머 간격은 Program과 같다 (주기 60초, 저장 300초, 입력 확인 2초, 맨 앞 창 확인 1초).
        /// </summary>
        static void RandomUsage(int seed, bool crashes, List<string> bad)
        {
            var rnd = new Random(seed);
            string[] apps = { "a.exe", "b.exe", "c.exe", null };
            var env = new FakeEnv { Base = new DateTime(2026, 3, 31, 22, 0, 0).AddMinutes(rnd.Next(100)) };   // 자정과 월말을 넘긴다
            string dir = NewDir();
            env.Visible.Add("a.exe");
            var t = NewTracker(env, dir);
            bool locked = false, off = false, asleep = false;
            double tick = 60, flush = 300, idlePoll = 0, fgPoll = 0, next = 5, end = 3600 + rnd.Next(3600), slept = 0;
            int missedSleeps = 0;
            Action<double> sleep = sec => { env.T += sec; slept += sec; end += sec; tick = env.T + rnd.Next(1, 60); flush = env.T + rnd.Next(1, 300); };
            while (env.T < end)
            {
                idlePoll = !t.NeedsIdlePoll ? double.MaxValue : idlePoll > env.T && idlePoll < double.MaxValue ? idlePoll : env.T + 2;
                fgPoll = !t.NeedsForegroundPoll ? double.MaxValue : fgPoll > env.T && fgPoll < double.MaxValue ? fgPoll : env.T + 1;
                env.T = Math.Min(Math.Min(tick, flush), Math.Min(next, Math.Min(idlePoll, fgPoll)));
                if (env.T >= idlePoll) t.IdlePoll();
                if (env.T >= fgPoll) t.PollForeground(true);
                if (env.T >= tick) { if (!asleep) t.Tick(); tick += 60; }
                if (env.T >= flush) { if (!asleep) t.Flush(); flush += 300; }
                if (env.T < next) continue;

                double wait = rnd.Next(10) < 7 ? rnd.Next(1, 40) : rnd.Next(40, 700);
                string app = apps[rnd.Next(4)];
                int k = rnd.Next(100);
                if (asleep) { sleep(rnd.Next(1, 4000)); asleep = false; t.SetSuspended(false); }
                else if (k < 35) env.LastInputT = env.T;
                else if (k < 63)
                {
                    if (k < 55) env.LastInputT = env.T;      // 나머지는 입력 없는 창 바뀜 (알림 창 등)
                    env.Fg = app; env.FgHwnd = (IntPtr)(env.FgHwnd.ToInt64() + 1);
                    if (app != null) env.Visible.Add(app);
                    if (rnd.Next(10) > 0) t.OnForeground(env.FgHwnd);   // 열 번에 한 번은 알림이 빠진다
                }
                else if (k < 68) { if (app != null && !env.Audio.Remove(app)) env.Audio.Add(app); }
                else if (k < 71) env.Full = !env.Full;
                else if (k < 75) { env.Watched = env.Watched == null ? app : null; if (env.Watched != null) env.Visible.Add(app); }
                else if (k < 79) { locked = !locked; if (!locked) env.LastInputT = env.T; t.SetLocked(locked); }
                else if (k < 82) { off = !off; t.SetDisplayOff(off); }
                else if (k < 85) { asleep = true; t.SetSuspended(true); }
                else if (k < 88) { sleep(rnd.Next(200, 4000)); missedSleeps++; }   // 절전 알림 없이 잠
                else if (k < 92) { env.LastInputT = env.T; t.SetPause(t.IsPaused ? 0 : rnd.Next(2) == 0 ? -1 : rnd.Next(1, 20)); }
                else if (k < 94) { env.LastInputT = env.T; t.SetExcluded(new[] { app ?? "none.exe" }); }
                else if (k < 97) t.Flush();
                else if (crashes)
                {
                    env.T += rnd.Next(1, 600);
                    t = NewTracker(env, dir);
                    if (locked) t.SetLocked(true);
                    if (off) t.SetDisplayOff(true);
                }
                next = env.T + wait;
            }
            if (asleep) t.SetSuspended(false);
            t.Shutdown();

            var kinds = new Dictionary<char, List<RawSeg>> { { 'A', new List<RawSeg>() }, { 'U', new List<RawSeg>() }, { 'P', new List<RawSeg>() }, { 'R', new List<RawSeg>() } };
            foreach (var s in UsageReader.Read(dir, env.Base.Date, env.Now().Date.AddDays(1), env.Now(), false)) kinds[s.Kind].Add(s);
            Action<string, double, double> limit = (what, sec, max) => { if (sec > max) bad.Add("시드 " + seed + " " + what + " " + (int)sec + "초"); };
            double sum = 0, longest = 0;
            foreach (var a in kinds['A']) { sum += a.Seconds; longest = Math.Max(longest, Outside(a, kinds['U'])); }
            limit("활성끼리 겹침", sum - UsageReader.UnionSeconds(new List<RawSeg>(kinds['A'])), 5 + kinds['A'].Count * 0.05);
            limit("활성이 PC 사용 밖", longest, Tracker.HoldWithoutInputMs / 1000 + 3);   // 입력 뒤 이만큼 안의 창 바뀜은 되감지 않는다
            double used = 0;
            foreach (var u in kinds['U']) used += Outside(u, kinds['P']);
            limit("PC 사용이 PC 켜짐 밖", used, 5);
            limit("PC 켜짐이 깨어 있던 시간보다 긺", UsageReader.UnionSeconds(kinds['P']) - (env.T - slept), 5 + missedSleeps * 60);   // 알림 없는 절전은 마지막 확인 + 1주기까지
            limit("닫히지 않은 구간", new SessionWriter(dir).Recover(env.Now()), 0);
        }

        /// <summary>s 가운데 cover의 어느 구간에도 들지 않는 시간(초).</summary>
        static double Outside(RawSeg s, List<RawSeg> cover)
        {
            cover.Sort((a, b) => a.Start.CompareTo(b.Start));
            double sec = 0;
            DateTime t = s.Start;
            foreach (var c in cover)
            {
                if (c.End <= t) continue;
                if (c.Start >= s.End) break;
                if (c.Start > t) sec += (c.Start - t).TotalSeconds;
                t = c.End;
                if (t >= s.End) return sec;
            }
            return sec + (s.End - t).TotalSeconds;
        }
    }
}

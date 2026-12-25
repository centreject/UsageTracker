using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace UsageTracker
{
    // 자체 시험: 앱 인식(실행기·CLI·소리), 시작 메뉴, 업데이트 판단
    static partial class SelfTest
    {
        static void T19_HostTargets()
        {
            Func<string, string, string> name = (exe, cmd) => { var r = HostApps.Target(exe, cmd); return r == null ? null : r.Item1; };
            True("java -jar", name("javaw.exe", "\"C:\\Java\\bin\\javaw.exe\" -Xmx2G -jar \"D:\\Games\\My Launcher.jar\" --nogui") == "My Launcher.jar");
            True("java 메인 클래스", name("java.exe", "java -cp lib\\a.jar;b.jar com.example.App arg") == "com.example.App");
            True("java -m 모듈", name("java.exe", "java -p mods -m org.foo/org.foo.Main") == "org.foo");
            True("java 모듈 옵션 값은 실행 대상이 아님 (Forge 마인크래프트)", name("javaw.exe",
                "javaw.exe -cp a.jar;b.jar -p boot.jar --add-modules ALL-MODULE-PATH --add-opens java.base/java.util.jar=cpw.mods.securejarhandler --add-exports jdk.naming.dns/com.sun.jndi.dns=java.naming cpw.mods.bootstraplauncher.BootstrapLauncher --username x") == "cpw.mods.bootstraplauncher.BootstrapLauncher");
            True("java 옵션 값 뒤의 -jar", name("java.exe", "java --add-opens java.base/java.lang=ALL-UNNAMED -jar server.jar") == "server.jar");
            True("java 인자 파일(@파일)은 실행 대상이 아님", name("java.exe", "java @C:\\Temp\\idea_arg_file1703 com.example.App") == "com.example.App");
            True("python 스크립트", name("python.exe", "C:\\Python\\python.exe -u C:\\bots\\bot.py --x 1") == "bot.py");
            True("python -m", name("pythonw.exe", "pythonw.exe -m idlelib") == "idlelib");
            True("python -c는 구분 안 함", name("python.exe", "python -c \"print(1)\"") == null);
            True("node 스크립트", name("node.exe", "node --inspect server.js") == "server.js");
            True("mmc 콘솔", name("mmc.exe", "\"C:\\WINDOWS\\system32\\mmc.exe\" \"C:\\WINDOWS\\system32\\devmgmt.msc\"") == "devmgmt.msc");
            True("인자 없음", name("python.exe", "python.exe") == null);
            var full = HostApps.Target("python.exe", "python C:\\bots\\bot.py");
            True("실행 대상 경로", full != null && full.Item2 == "C:\\bots\\bot.py");
            True("따옴표·역슬래시 분리", HostApps.Split("a \"b c\" d\\\\\"e f\"").Count == 3);
        }

        static void T20_CommandLine()
        {
            string cmd = HostApps.CommandLine((uint)Process.GetCurrentProcess().Id);
            True("자기 명령줄을 읽음 (--selftest 포함)", cmd != null && cmd.Contains("--selftest"));
        }

        static void T21_AudioMemory()
        {
            long sec = Stopwatch.Frequency;
            var m = new AudioMemory(150 * sec);
            True("들리면 소리 냄", m.Update(new[] { "a.exe" }, 0).Contains("a.exe"));
            True("60초 뒤 잠깐 조용해도 유지", m.Update(new string[0], 60 * sec).Contains("a.exe"));
            True("120초 뒤에도 유지", m.Update(new string[0], 120 * sec).Contains("a.exe"));
            True("180초 동안 조용하면 해제", !m.Update(new string[0], 180 * sec).Contains("a.exe"));
        }

        static void T23_Shortcut()
        {
            string dir = NewDir();
            string lnk = Path.Combine(dir, "test.lnk");
            string exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            True("처음엔 만든다", StartMenu.Ensure(exe, lnk));
            True("대상 경로가 맞다", string.Equals(StartMenu.Target(lnk), exe, StringComparison.OrdinalIgnoreCase));
            True("같으면 다시 만들지 않는다", !StartMenu.Ensure(exe, lnk));
            string other = Path.Combine(Environment.SystemDirectory, "calc.exe");
            True("exe를 옮기면 고친다", StartMenu.Ensure(other, lnk) && string.Equals(StartMenu.Target(lnk), other, StringComparison.OrdinalIgnoreCase));
        }

        static void T26_CliPick()
        {
            Func<uint, uint, string, CliApps.Proc> P = (pid, ppid, exe) => new CliApps.Proc { Pid = pid, ParentPid = ppid, Exe = exe };
            var procs = new List<CliApps.Proc>
            {
                P(1, 0, "explorer.exe"),
                P(10, 1, "WindowsTerminal.exe"),
                P(11, 10, "cmd.exe"),          // 터미널 탭의 셸
                P(12, 11, "claude.exe"),       // ← CLI 도구 (실측 구조: 도구 ← cmd ← WindowsTerminal)
                P(13, 12, "node.exe"),         // 도구의 자식은 세지 않음
                P(14, 11, "conhost.exe"),      // 콘솔 호스트는 무시
                P(20, 10, "pwsh.exe"),
                P(21, 20, "cmd.exe"),          // 셸 안의 셸
                P(22, 21, "python.exe"),       // ← CLI 도구
                P(30, 1, "cmd.exe"),           // Win+R로 연 cmd (부모 탐색기)
                P(31, 30, "ping.exe"),         // ← CLI 도구
                P(40, 1, "Claude.exe"),        // 다른 앱
                P(41, 40, "cmd.exe"),          // 앱이 뒤에서 띄운 셸
                P(42, 41, "powershell.exe"),
                P(43, 42, "git.exe"),          // 세지 않음
                P(50, 99, "cmd.exe"),          // 부모가 이미 끝난 셸
                P(51, 50, "node.exe"),         // 세지 않음
            };
            var picked = CliApps.Pick(procs);
            picked.Sort();
            True("터미널·탐색기에서 연 셸의 자식만: 12, 22, 31 (실제 " + string.Join(",", picked) + ")",
                picked.Count == 3 && picked[0] == 12 && picked[1] == 22 && picked[2] == 31);
        }

        static void T27_NodePackage()
        {
            True("범위 있는 패키지", HostApps.NodePackage(@"C:\Users\u\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\cli.js") == "claude-code");
            True("일반 패키지", HostApps.NodePackage(@"C:\x\node_modules\typescript\bin\tsc") == "typescript");
            True("node_modules 밖", HostApps.NodePackage(@"C:\proj\server.js") == null);
            var t = HostApps.Target("node.exe", "\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\Users\\u\\AppData\\Roaming\\npm\\node_modules\\@anthropic-ai\\claude-code\\cli.js\" --resume");
            True("node + npm CLI → 패키지 이름", t != null && t.Item1 == "claude-code");
        }

        static void T28_CliExcludeWindowed()
        {
            Func<uint, uint, string, CliApps.Proc> P = (pid, ppid, exe) => new CliApps.Proc { Pid = pid, ParentPid = ppid, Exe = exe };
            var procs = new List<CliApps.Proc>
            {
                P(10, 1, "WindowsTerminal.exe"),
                P(11, 10, "cmd.exe"),
                P(12, 11, "claude.exe"),     // 창 없음 → CLI
                P(13, 11, "notepad.exe"),    // cmd에서 띄운 메모장: 창 있음 → CLI 아님
            };
            var picked = CliApps.Pick(procs, new HashSet<uint> { 13 });
            True("창 있는 notepad는 빠지고 claude만 (실제 " + string.Join(",", picked) + ")", picked.Count == 1 && picked[0] == 12);
        }

        static void T29_LastRun()
        {
            var env = NewEnv(); string dir = NewDir();
            env.Visible.Add("cli:claude.exe");   // 실행 중인 CLI (활성 기록은 없음)
            var t = NewTracker(env, dir);
            env.At(60); env.Visible.Clear(); t.Tick();   // CLI 종료
            env.At(120); t.Shutdown();
            var now = env.Base.AddSeconds(200);
            var lastActive = UsageReader.LastUsed(dir, new[] { "cli:claude.exe" }, now, 'A');
            var lastRun = UsageReader.LastUsed(dir, new[] { "cli:claude.exe" }, now, 'R');
            True("활성 기록은 없음", lastActive == null);
            True("마지막 실행 = 종료 시각", lastRun != null && Math.Abs((lastRun.Value - env.Base.AddSeconds(60)).TotalSeconds) <= 1);
        }

        static void T33_HostEdgeAndClean()
        {
            Func<string, string, string> name = (exe, cmd) => { var r = HostApps.Target(exe, cmd); return r == null ? null : r.Item1; };
            True("node -e 특수문자 예외 없음", name("node.exe", "node -e \"console.log('a|b<c>')\"") == null);
            True("node --eval 무시", name("node.exe", "node --eval \"1+1\"") == null);
            True("node -p 무시", name("node.exe", "node -p \"process.version\"") == null);
            True("node -r·--env-file 뒤 스크립트 인식", name("node.exe", "node -r dotenv/config --env-file .env server.js") == "server.js");
            True("python 금지 문자 예외 없음", name("python.exe", "python \"bad|script.py\"") == null);
            string cleaned = name("java.exe", "java \"com.app\tbad\nname\"");
            True("제어문자 제거", cleaned != null && cleaned.IndexOf('\t') < 0 && cleaned.IndexOf('\n') < 0);

            string dir = NewDir();
            var w = new SessionWriter(dir);
            var start = new DateTime(2026, 3, 10, 10, 0, 0);
            w.AddClosed(new Segment { Kind = 'A', AppId = "bad\tid\n.exe", Start = start }, start.AddSeconds(10));
            w.Flush(start.AddSeconds(10), new Segment[0]);
            bool allFourCols = true;
            foreach (var line in File.ReadAllLines(SessionFormat.FileFor(dir, start), Encoding.UTF8))
            {
                var p = line.Split('\t');
                if (p[0] == "A" && p.Length != 4) allFourCols = false;
            }
            True("AppId 탭·줄바꿈이 TSV 열을 깨지 않음", allFourCols);
        }

        static void T41_UpdateDecision()
        {
            Func<string, Version> V = s => new Version(s);
            True("새 버전이면 알림", UpdateState.ShouldNotify(V("0.8.5"), V("0.9.0"), "", false));
            True("같은 버전이면 알림 없음", !UpdateState.ShouldNotify(V("0.9.0"), V("0.9.0"), "", false));
            True("다시 알리지 않기로 고른 버전은 알림 없음", !UpdateState.ShouldNotify(V("0.8.5"), V("0.9.0"), "0.9.0", false));
            True("다시 알리지 않기 뒤 더 새 버전(0.9.1)은 알림", UpdateState.ShouldNotify(V("0.8.5"), V("0.9.1"), "0.9.0", false));
            True("직접 확인은 건너뛴 버전도 보여 줌", UpdateState.ShouldNotify(V("0.8.5"), V("0.9.0"), "0.9.0", true));
            True("태그 v0.9.1 읽기", UpdateState.ParseTag("v0.9.1") == V("0.9.1"));
            True("태그 1.0.0-rc1 읽기", UpdateState.ParseTag("1.0.0-rc1") == V("1.0.0"));
            True("이상한 태그는 무시", UpdateState.ParseTag("latest") == null);

            string json = "[" +
                "{\"tag_name\":\"v1.1.0\",\"draft\":true,\"prerelease\":false,\"assets\":[]}," +
                "{\"tag_name\":\"v1.0.1-beta\",\"draft\":false,\"prerelease\":true,\"assets\":[]}," +
                "{\"tag_name\":\"v1.0.0\",\"draft\":false,\"prerelease\":false,\"body\":\"첫 정식\",\"assets\":[" +
                    "{\"name\":\"UsageTracker-v1.0.0.zip\",\"browser_download_url\":\"https://x/z.zip\"}," +
                    "{\"name\":\"UsageTracker-v1.0.0.zip.sha256\",\"browser_download_url\":\"https://x/z.zip.sha256\"}," +
                    "{\"name\":\"UsageTracker-v1.0.0.zip.sha256.sig\",\"browser_download_url\":\"https://x/z.zip.sha256.sig\"}]}," +
                "{\"tag_name\":\"v0.9.0\",\"draft\":false,\"prerelease\":true,\"assets\":[]}]";
            True("1.0 전: 초안은 빼고 가장 높은 버전(사전 릴리스 포함)", PickVersion(json, "0.8.5") == "1.0.1");
            True("1.0부터: 정식 릴리스만, 업데이트 파일 확인", PickVersion(json, "1.0.0") == "1.0.0+files");

            var dir = NewDir();
            var st = UpdateState.Load(dir);
            True("처음엔 바로 확인 대상", st.NextCheck == DateTime.MinValue);
            st.LastCheck = new DateTime(2026, 11, 27, 10, 0, 0); st.SkipVersion = "0.9.0"; st.Save();
            var st2 = UpdateState.Load(dir);
            True("다음 확인은 일주일 뒤", st2.NextCheck == new DateTime(2026, 12, 4, 10, 0, 0));
            True("건너뛴 버전 저장", st2.SkipVersion == "0.9.0");
        }

        static void T42_UpdateSafety()
        {
            True("릴리스 페이지 HTTPS 허용", Ui.Updater.IsSafeReleasePage("https://github.com/centreject/UsageTracker/releases/tag/v1.0.0"));
            True("릴리스 페이지 HTTP 거부", !Ui.Updater.IsSafeReleasePage("http://github.com/centreject/UsageTracker/releases/tag/v1.0.0"));
            True("릴리스 페이지 file 스킴 거부", !Ui.Updater.IsSafeReleasePage("file:///C:/Windows/notepad.exe"));
            True("릴리스 페이지 타 저장소 거부", !Ui.Updater.IsSafeReleasePage("https://github.com/other/repo/releases"));

            True("다운로드 github.com 허용", Ui.Updater.IsSafeDownloadUrl("https://github.com/centreject/UsageTracker/releases/download/v1.0.0/UsageTracker-v1.0.0.zip"));
            True("다운로드 githubusercontent 허용", Ui.Updater.IsSafeDownloadUrl("https://objects.githubusercontent.com/github-production-release-asset/x.zip"));
            True("다운로드 외부 호스트 거부", !Ui.Updater.IsSafeDownloadUrl("https://evil.example.com/UsageTracker.zip"));
            True("다운로드 HTTP 거부", !Ui.Updater.IsSafeDownloadUrl("http://objects.githubusercontent.com/x.zip"));

            // 같은 버전 번호의 사전 릴리스(1.0.0-rc1)보다 정식 릴리스(1.0.0)가 우선
            string tieJson = "[" +
                "{\"tag_name\":\"v1.0.0-rc1\",\"draft\":false,\"prerelease\":true,\"assets\":[]}," +
                "{\"tag_name\":\"v1.0.0\",\"draft\":false,\"prerelease\":false,\"assets\":[" +
                    "{\"name\":\"UsageTracker-v1.0.0.zip\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.0/a.zip\"}," +
                    "{\"name\":\"UsageTracker-v1.0.0.zip.sha256\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.0/a.zip.sha256\"}," +
                    "{\"name\":\"UsageTracker-v1.0.0.zip.sha256.sig\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.0/a.zip.sha256.sig\"}]}]";
            True("동률 버전에서 정식 릴리스 우선", PickVersion(tieJson, "0.9.4") == "1.0.0+files");

            // 서명이 없는 릴리스는 자동 업데이트 대상 아님, 다른 zip의 해시와 짝짓지 않음
            string noSig = "[{\"tag_name\":\"v1.0.1\",\"draft\":false,\"prerelease\":false,\"assets\":[" +
                "{\"name\":\"UsageTracker-v1.0.1.zip\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.1/a.zip\"}," +
                "{\"name\":\"UsageTracker-v1.0.1.zip.sha256\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.1/a.zip.sha256\"}]}]";
            True("서명 없으면 자동 업데이트 파일 없음", PickVersion(noSig, "1.0.0") == "1.0.1");
            string otherPair = "[{\"tag_name\":\"v1.0.1\",\"draft\":false,\"prerelease\":false,\"assets\":[" +
                "{\"name\":\"UsageTracker-v1.0.1.zip\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.1/a.zip\"}," +
                "{\"name\":\"Other.zip.sha256\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.1/o.zip.sha256\"}," +
                "{\"name\":\"Other.zip.sha256.sig\",\"browser_download_url\":\"https://github.com/centreject/UsageTracker/releases/download/v1.0.1/o.zip.sha256.sig\"}]}]";
            True("다른 zip의 해시·서명과 짝짓지 않음", PickVersion(otherPair, "1.0.0") == "1.0.1");

            // ProductVersion 접두사 오탐 방지 (0.9.1 vs 0.9.10)
            True("정확한 버전 일치", Ui.Updater.IsVersionMatch("0.9.1", new Version("0.9.1")));
            True("0.9.10은 0.9.1과 다름", !Ui.Updater.IsVersionMatch("0.9.10", new Version("0.9.1")));
            True("빈 버전 거부", !Ui.Updater.IsVersionMatch("", new Version("0.9.1")));
        }

        static void T44_GamepadAndTooltip()
        {
            bool expired;
            True("정상 경과 유지", Gamepad.ClampElapsed(60000, out expired) == 60000 && !expired);
            True("24시간 이상 경과 시 만료 초기화", Gamepad.ClampElapsed(24U * 3600U * 1000U, out expired) == uint.MaxValue && expired);

            True("1분 미만은 빈 문자열", Program.FormatTodayUsed(30) == "");
            True("5분 표시", Program.FormatTodayUsed(300) == "5분");
            True("정각 시간은 0분 생략", Program.FormatTodayUsed(3600) == "1시간");
            True("시간+분 표시", Program.FormatTodayUsed(3660) == "1시간 1분");
        }

        static void T46_ReplaceRollbackAndTheme()
        {
            string d = NewDir();
            Ui.Recorder.DataDir = d;
            string exe = Path.Combine(d, "UsageTracker.exe");
            File.WriteAllText(exe, "OLD");
            bool threw = false;
            try { Ui.Updater.Replace(exe, Path.Combine(d, "missing.exe"), null, d, true); }
            catch { threw = true; }
            True("교체 파일 누락 시 예외 발생", threw);
            True("교체 실패 시 기존 exe 원복", File.Exists(exe) && File.ReadAllText(exe) == "OLD");
            True("원복 후 .old 잔여 없음", !File.Exists(exe + ".old"));

            using (var dangerLink = new System.Windows.Forms.LinkLabel { Tag = "danger" })
            using (var normalLink = new System.Windows.Forms.LinkLabel())
            {
                var dark = Ui.Theme.DarkTheme();
                Ui.Themer.Apply(dangerLink, dark);
                Ui.Themer.Apply(normalLink, dark);
                var darkDanger = dangerLink.LinkColor;
                True("오류 링크는 일반 링크와 다른 붉은 계열",
                    darkDanger != normalLink.LinkColor && darkDanger.R > darkDanger.G && darkDanger.R > darkDanger.B);
                True("링크 클릭·방문 색도 동일 적용",
                    dangerLink.ActiveLinkColor == darkDanger && dangerLink.VisitedLinkColor == darkDanger);
                var light = Ui.Theme.Light();
                Ui.Themer.Apply(dangerLink, light);
                Ui.Themer.Apply(normalLink, light);
                True("라이트 전환 시 색이 갱신되고 일반 링크와 구분",
                    dangerLink.LinkColor != darkDanger && dangerLink.LinkColor != normalLink.LinkColor);
            }
        }

        static void T49_UiPolishAndCheckBox()
        {
            using (var cb = new Ui.Themer.ThemedCheckBox { Text = "숨긴 항목 보기", AutoSize = true, Font = System.Drawing.SystemFonts.MessageBoxFont })
            {
                var text = System.Windows.Forms.TextRenderer.MeasureText(cb.Text, cb.Font, new System.Drawing.Size(int.MaxValue, int.MaxValue),
                    System.Windows.Forms.TextFormatFlags.NoPrefix | System.Windows.Forms.TextFormatFlags.SingleLine);
                var pref = cb.GetPreferredSize(System.Drawing.Size.Empty);
                True("체크 상자 자동 너비가 글자보다 상자·여백만큼 넉넉함", pref.Width >= text.Width + 16 && pref.Height >= text.Height);
            }

            var day = new DateTime(2026, 11, 30);
            True("일 보기 자정 시작은 00:00", Ui.MainForm.FormatPeriodEdge(day, day, true) == "00:00");
            True("일 보기 일반 시각", Ui.MainForm.FormatPeriodEdge(day.AddHours(9).AddMinutes(5), day, true) == "09:05");
            True("일 보기 자정 종료는 24:00", Ui.MainForm.FormatPeriodEdge(day.AddDays(1), day, true) == "24:00");
            True("주·월 보기 시각 형식", Ui.MainForm.FormatPeriodEdge(day.AddHours(9).AddMinutes(5), day, false) == "11월 30일 09:05");

            True("라이트·다크 팔레트 길이 일치",
                Ui.Theme.Light().Palette.Length == Ui.Theme.DarkTheme().Palette.Length && Ui.Theme.Light().Palette.Length >= 8);

            string d = NewDir();
            var m = new DateTime(2026, 3, 1);
            File.WriteAllText(SessionFormat.FileFor(d, m),
                "V\t1\r\nA\t2026-03-05 08:30:00\t2026-03-05 09:00:00\ta.exe\r\nF\t2026-03-05 09:00:00\r\n",
                new UTF8Encoding(false));
            var fm = UsageReader.FirstMonth(d);
            True("첫 기록 조회(캐시 월 재사용)", UsageReader.FirstRecord(d, fm) == new DateTime(2026, 3, 5, 8, 30, 0)
                && UsageReader.FirstRecord(d, fm) == UsageReader.FirstRecord(d));
        }

        static void T52_SignatureAndFiles()
        {
            // 1) 업데이트 해시 파일 서명 확인 (시험용 키로 서명)
            string zipName = "UsageTracker-v1.0.0.zip";
            string hash = new string('a', 64);
            byte[] sha = Encoding.UTF8.GetBytes(hash + "  " + zipName + "\n");
            string pub, sig;
            using (var rsa = new System.Security.Cryptography.RSACryptoServiceProvider(2048))
            {
                rsa.PersistKeyInCsp = false;
                pub = rsa.ToXmlString(false);
                sig = Convert.ToBase64String(rsa.SignData(sha, System.Security.Cryptography.HashAlgorithmName.SHA256,
                    System.Security.Cryptography.RSASignaturePadding.Pkcs1));
            }
            True("서명이 맞으면 해시 값", Throws(() => Ui.Updater.CheckSignedHash(sha, sig, zipName, pub)) == null
                && Ui.Updater.CheckSignedHash(sha, sig, zipName, pub) == hash);
            byte[] tampered = Encoding.UTF8.GetBytes(new string('b', 64) + "  " + zipName + "\n");
            True("내용이 바뀌면 거부", Throws(() => Ui.Updater.CheckSignedHash(tampered, sig, zipName, pub)) != null);
            True("다른 zip 이름이면 거부", Throws(() => Ui.Updater.CheckSignedHash(sha, sig, "Other.zip", pub)) != null);
            True("내장 공개키로는 시험 키 서명 거부", !UpdateKey.Verify(sha, sig));
            True("깨진 서명 텍스트 거부", !UpdateKey.Verify(sha, "not base64!"));
            string otherPub;
            using (var other = new System.Security.Cryptography.RSACryptoServiceProvider(2048)) { other.PersistKeyInCsp = false; otherPub = other.ToXmlString(false); }
            True("두 번째 키와 맞으면 통과 (예비 키 경로)", UpdateKey.VerifyAny(sha, sig, new[] { otherPub, pub }));
            True("어느 키와도 안 맞으면 거부", !UpdateKey.VerifyAny(sha, sig, new[] { otherPub, UpdateKey.PublicKeyXml, UpdateKey.BackupPublicKeyXml }));
            True("예비 키는 주 키와 다름", UpdateKey.BackupPublicKeyXml != UpdateKey.PublicKeyXml);

            // 2) 설정 저장 때 모르는 키 보존
            string d = NewDir();
            File.WriteAllText(Path.Combine(d, "settings.ini"), "idleMinutes=7\r\nfutureKey=42\r\n");
            var st = new Settings(d);
            st.AutoStart = false;
            st.Save();
            var kv = IniFile.ReadDictionary(Path.Combine(d, "settings.ini"));
            True("모르는 키 보존", kv.ContainsKey("futureKey") && kv["futureKey"] == "42");
            True("아는 키 저장", kv["idleMinutes"] == "7" && kv["autoStart"] == "0");
            True("임시 파일 남지 않음", Directory.GetFiles(d, "*.tmp").Length == 0);

            // 3) 미래 달 파일이 있어도 이번 달 열린 구간 복구
            var env = NewEnv(); string d2 = NewDir();
            foreach (var m in new[] { "2099-01", "2099-02" })
                File.WriteAllText(Path.Combine(d2, "sessions-" + m + ".tsv"), "V\t1\r\nF\t" + m + "-01 00:00:00\r\n");
            var t = NewTracker(env, d2);
            env.At(30); t.Flush();
            env.At(100);                            // 비정상 종료 뒤 다시 시작
            var t2 = NewTracker(env, d2);
            env.At(110); t2.Shutdown();
            Near("미래 파일을 건너뛰고 복구 (30초 + 10초)", 40, Get(Sum(d2, env.Base).Active, "a.exe"));

            // 4) 오류 로그가 1MB를 넘으면 지우지 않고 .old로 돌림
            string d3 = NewDir();
            ErrorLog.Init(d3);
            File.WriteAllText(ErrorLog.FilePath, new string('x', 1024 * 1024 + 10));
            ErrorLog.Write("selftest", new Exception("rotate"));
            True("이전 로그는 error.log.old로", File.Exists(ErrorLog.FilePath + ".old") && new FileInfo(ErrorLog.FilePath + ".old").Length > 1024 * 1024);
            True("새 로그는 작게 다시 시작", new FileInfo(ErrorLog.FilePath).Length < 4096);
        }

        static string PickVersion(string json, string current)
        {
            var r = Ui.Updater.Pick(Ui.Updater.ParseReleases(json), new Version(current));
            return r == null ? null : r.Version.ToString(3) + (Ui.Updater.HasUpdateFiles(r) ? "+files" : "");
        }

        static Exception Throws(Action a)
        {
            try { a(); return null; }
            catch (Exception ex) { return ex; }
        }

        static void T69_NameWithoutExe()
        {
            // Unity로 만든 게임처럼 버전 정보가 없는 exe: 파일 이름에서 .exe를 뗀 이름
            string dir = NewDir(), exe = Path.Combine(dir, "Lethal Company.exe");
            File.WriteAllText(exe, "");
            var r = new AppResolver(new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase));
            string id = r.Register(exe, 0, 0);
            True("ID는 그대로", id == "lethal company.exe");
            True("이름에서 .exe를 뗌 (실제 " + r.NameOf(id) + ")", r.NameOf(id) == "Lethal Company");

            // 이미 "이름.exe"로 적힌 기록도 읽을 때 같게
            var w = new SessionWriter(dir);
            w.AppendAppInfo(new List<AppInfo> {
                new AppInfo { Id = "old.exe", Name = "Old.exe", Path = "", FirstSeen = new DateTime(2026, 3, 10) },
                new AppInfo { Id = "b.exe", Name = "Bandizip", Path = "", FirstSeen = new DateTime(2026, 3, 10) } });
            var info = w.LoadAppInfo();
            True("옛 기록의 이름도", info["old.exe"].Name == "Old" && info["b.exe"].Name == "Bandizip");
        }

        static void T62_AppIdCollision()
        {
            // 서로 다른 앱(메모장·명령 프롬프트)을 같은 이름 tool.exe로 두 폴더에 둔다
            string dir = NewDir();
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string a = Path.Combine(dir, "a"), b = Path.Combine(dir, "b"), c = Path.Combine(dir, "c");
            foreach (var d in new[] { a, b, c }) Directory.CreateDirectory(d);
            string pa = Path.Combine(a, "tool.exe"), pb = Path.Combine(b, "tool.exe"), pc = Path.Combine(c, "tool.exe");
            File.Copy(Path.Combine(sys, "notepad.exe"), pa);
            File.Copy(Path.Combine(sys, "cmd.exe"), pb);
            File.Copy(Path.Combine(sys, "notepad.exe"), pc);   // 같은 앱의 다른 폴더 (버전 폴더 흉내)
            string log = Path.Combine(dir, AppResolver.CollisionFile);

            var r = new AppResolver(new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase), dir);
            True("같은 ID로 합쳐짐 (기존 동작 유지)", r.Register(pa, 0, 0) == "tool.exe" && r.Register(pb, 0, 0) == "tool.exe");
            r.Register(pc, 0, 0);
            r.Register(pb, 0, 0);
            var lines = File.Exists(log) ? File.ReadAllLines(log, Encoding.UTF8) : new string[0];
            True("이름이 다른 앱만 한 줄 (실제 " + lines.Length + "줄)", lines.Length == 1
                && lines[0].Split('\t').Length == 6 && lines[0].Contains(pb) && lines[0].Contains(pa));

            // 다시 시작해도 같은 충돌은 또 적지 않는다
            var r2 = new AppResolver(new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase)
                { { "tool.exe", new AppInfo { Id = "tool.exe", Name = r.NameOf("tool.exe"), Path = pa } } }, dir);
            r2.Register(pb, 0, 0);
            True("재시작 뒤 중복 기록 없음", File.ReadAllLines(log, Encoding.UTF8).Length == 1);

            // 앱 기록 삭제: 그 앱의 충돌 줄만 지운다 (다른 앱 줄은 남김)
            File.AppendAllText(log, "2026-12-01 00:00:00\tother.exe\tC:\\x\\other.exe\tX\tC:\\y\\other.exe\tY\r\n", new UTF8Encoding(false));
            DataMaintenance.DeleteApps(dir, new[] { "TOOL.exe" });
            var left = File.ReadAllLines(log, Encoding.UTF8);
            True("기록 삭제한 앱의 충돌 줄만 지움", left.Length == 1 && left[0].Split('\t')[1] == "other.exe");
            DataMaintenance.DeleteApps(dir, new[] { "other.exe" });
            True("충돌 줄이 모두 지워지면 파일도 지움", !File.Exists(log));

            File.AppendAllText(log, "2026-12-01 00:00:00\tother.exe\tC:\\x\\other.exe\tX\tC:\\y\\other.exe\tY\r\n", new UTF8Encoding(false));
            DataMaintenance.ResetAll(dir);
            True("전체 초기화가 충돌 기록도 지움", !File.Exists(log));
        }
    }
}

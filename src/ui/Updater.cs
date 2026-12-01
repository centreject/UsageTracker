using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 새 버전 확인·업데이트. 기록 모드는 네트워크를 쓰지 않고, 일주일에 한 번 이 프로세스(--ui --update-check)를 띄우기만 한다.
    /// GitHub 릴리스 목록에서 버전만 받아 오고(사용 기록·PC 정보는 보내지 않음), 새 버전이 있으면 팝업으로 묻는다.
    /// "이 버전은 다시 알리지 않기"는 그 버전까지만: 더 새 버전이 나오면 다시 알린다.
    /// 업데이트: .sha256과 서명(.sha256.sig)을 받아 공개키(UpdateKey)로 확인 → zip을 받아 해시 확인 → 기록 모드 저장 후 종료 → 실행 파일 바꾸기(실행 중 파일은 이름만 바꿔 둠) → 다시 실행.
    /// </summary>
    static class Updater
    {
        public const string Repo = "centreject/UsageTracker";
        const string UserAgent = "UsageTracker-update-check";

        internal sealed class Release
        {
            public Version Version;
            public string Tag, Body, HtmlUrl, ZipName, ZipUrl, ShaUrl, SigUrl;
            public bool Prerelease;
        }

        public static Version CurrentVersion()
        {
            var v = typeof(Updater).Assembly.GetName().Version;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        public static int Run(string dataDir, bool manual, bool devMode, bool testAutoYes = false)
        {
            var theme = Theme.FromSystem();
            var settings = new Settings(dataDir);
            if (!manual && !settings.UpdateCheck) return 0;
            var state = UpdateState.Load(dataDir);
            DateTime now = DateTime.Now;
            if (!manual && state.LastCheck != DateTime.MinValue && now < state.NextCheck) return 0;

            // 실패해도 매번 다시 시도하지 않게 먼저 적어 둔다 (실패하면 하루 뒤 다시)
            state.LastCheck = now - (UpdateState.Interval - UpdateState.RetryAfterFailure);
            state.Save();

            Version current = CurrentVersion();
            List<Release> releases;
            try { releases = Fetch(); }
            catch (Exception ex)
            {
                ErrorLog.Write("update", ex);
                if (manual) Message("업데이트를 확인하지 못했습니다.\n" + ex.Message, MessageBoxIcon.Warning);
                return 0;
            }
            state.LastCheck = now;
            state.Save();

            var latest = Pick(releases, current);
            if (latest == null || !UpdateState.ShouldNotify(current, latest.Version, state.SkipVersion, manual))
            {
                if (manual) Message("현재 최신 버전(v" + current.ToString(3) + ")입니다.", MessageBoxIcon.Information);
                return 0;
            }

            if (!testAutoYes)
            using (var d = new UpdateDialog(theme, current, latest.Version, latest.Body, latest.HtmlUrl))
            {
                var r = d.ShowDialog();
                if (r != DialogResult.OK)
                {
                    if (d.SkipThisVersion)
                    {
                        state.SkipVersion = latest.Version.ToString(3);
                        state.Save();
                    }
                    return 0;
                }
            }
            try
            {
                Apply(latest, dataDir, devMode);
                if (testAutoYes) ErrorLog.Write("update-test", new Exception("updated to " + latest.Version.ToString(3)));
                else Message("v" + latest.Version.ToString(3) + "(으)로 업데이트했습니다.", MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                ErrorLog.Write("update", ex);
                if (!testAutoYes) Message("업데이트하지 못했습니다. 기존 버전을 그대로 사용합니다.\n" + ex.Message, MessageBoxIcon.Warning);
                return 1;
            }
        }

        static void Message(string text, MessageBoxIcon icon)
        {
            MessageBox.Show(text, "업데이트 - 사용 시간 기록", MessageBoxButtons.OK, icon);
        }

        // ---------- 확인 ----------

        static string Get(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Accept = "application/vnd.github+json";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        static List<Release> Fetch()
        {
            string json = Get("https://api.github.com/repos/" + Repo + "/releases?per_page=20");
            return ParseReleases(json);
        }

        /// <summary>GitHub 릴리스 목록 JSON에서 필요한 값만 꺼낸다 (자체 시험에서도 쓴다).</summary>
        internal static List<Release> ParseReleases(string json)
        {
            var list = new List<Release>();
            var arr = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.DeserializeObject(json) as object[];
            if (arr == null) return list;
            foreach (var o in arr)
            {
                var d = o as Dictionary<string, object>;
                if (d == null || IsTrue(d, "draft")) continue;
                var r = new Release
                {
                    Tag = Str(d, "tag_name"),
                    Body = Str(d, "body"),
                    HtmlUrl = Str(d, "html_url"),
                    Prerelease = IsTrue(d, "prerelease"),
                };
                r.Version = UpdateState.ParseTag(r.Tag);
                if (r.Version == null) continue;
                var assets = d.ContainsKey("assets") ? d["assets"] as object[] : null;
                var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (assets != null)
                    foreach (var ao in assets)
                    {
                        var a = ao as Dictionary<string, object>;
                        if (a == null) continue;
                        string name = Str(a, "name"), url = Str(a, "browser_download_url");
                        if (!string.IsNullOrEmpty(name) && url != null) byName[name] = url;
                    }
                PickAssets(r, byName);
                list.Add(r);
            }
            return list;
        }

        /// <summary>
        /// 릴리스 파일 고르기: zip은 이 버전 이름(UsageTracker-v&lt;버전&gt;.zip)을 우선하고, 해시·서명은 그 zip 이름에 .sha256·.sha256.sig를
        /// 붙인 파일만 짝으로 본다 (확장자만 보고 고르면 다른 zip의 해시와 짝지어질 수 있다).
        /// </summary>
        static void PickAssets(Release r, Dictionary<string, string> byName)
        {
            string zip = null;
            string expected = "UsageTracker-v" + r.Version.ToString(3) + ".zip";
            if (byName.ContainsKey(expected)) zip = expected;
            else
                foreach (var name in byName.Keys)
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { zip = name; break; }
            if (zip == null) return;
            r.ZipName = zip;
            r.ZipUrl = byName[zip];
            string url;
            if (byName.TryGetValue(zip + ".sha256", out url)) r.ShaUrl = url;
            if (byName.TryGetValue(zip + ".sha256.sig", out url)) r.SigUrl = url;
        }

        /// <summary>자동 업데이트에 필요한 파일(zip·해시·서명)이 모두 있는지.</summary>
        static bool HasUpdateFiles(Release r) { return r.ZipUrl != null && r.ShaUrl != null && r.SigUrl != null; }

        /// <summary>
        /// 해시 파일 내용을 확인한다: 서명이 공개키와 맞고, 첫 칸이 SHA-256 값이며, 파일 이름 칸이 있으면 zip 이름과 같아야 한다.
        /// 맞으면 해시 값(16진수)을, 아니면 예외를 던진다.
        /// </summary>
        internal static string CheckSignedHash(byte[] shaFile, string signature, string zipName, string publicKeyXml = UpdateKey.PublicKeyXml)
        {
            if (!UpdateKey.Verify(shaFile, signature, publicKeyXml))
                throw new Exception("업데이트 파일의 서명이 맞지 않습니다.");
            var parts = Encoding.UTF8.GetString(shaFile).Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0].Length != 64)
                throw new Exception("받은 확인 값(SHA-256) 파일 형식이 맞지 않습니다.");
            if (parts.Length > 1 && !string.Equals(parts[1].TrimStart('*'), zipName, StringComparison.OrdinalIgnoreCase))
                throw new Exception("확인 값(SHA-256) 파일이 다른 파일의 것입니다.");
            return parts[0];
        }

        /// <summary>가장 높은 버전. 1.0.0 전에는 사전 릴리스도 대상, 1.0.0부터는 정식 릴리스만. 같은 버전이면 정식을 우선.</summary>
        static Release Pick(List<Release> list, Version current)
        {
            Release best = null;
            foreach (var r in list)
            {
                if (r.Prerelease && current.Major >= 1) continue;
                if (best == null || r.Version > best.Version
                    || (r.Version == best.Version && !r.Prerelease && best.Prerelease))
                    best = r;
            }
            return best;
        }

        internal static string PickVersionForTest(string json, string current)
        {
            var r = Pick(ParseReleases(json), new Version(current));
            return r == null ? null : r.Version.ToString(3) + (HasUpdateFiles(r) ? "+files" : "");
        }

        /// <summary>릴리스 페이지 URL이 이 저장소의 HTTPS 주소인지 확인한다 (ShellExecute 스킴 악용 방지).</summary>
        internal static bool IsSafeReleasePage(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            return u.Scheme == Uri.UriSchemeHttps
                && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                && u.AbsolutePath.StartsWith("/" + Repo + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>업데이트 파일 다운로드 URL이 HTTPS GitHub 호스트인지 확인한다.</summary>
        internal static bool IsSafeDownloadUrl(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme != Uri.UriSchemeHttps) return false;
            return (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                    && u.AbsolutePath.StartsWith("/" + Repo + "/", StringComparison.OrdinalIgnoreCase))
                || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>받은 실행 파일의 ProductVersion이 대상 릴리스 버전과 정확히 일치하는지 확인한다 (0.9.1 vs 0.9.10 구분).</summary>
        internal static bool IsVersionMatch(string productVersion, Version expected)
        {
            Version got = UpdateState.ParseTag(productVersion);
            return got != null && expected != null && got == expected;
        }

        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string : null; }
        static bool IsTrue(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }

        // ---------- 업데이트 ----------

        sealed class TimeoutWebClient : WebClient
        {
            readonly int timeoutMs;
            public TimeoutWebClient(int timeoutMs) { this.timeoutMs = timeoutMs; }
            protected override WebRequest GetWebRequest(Uri address)
            {
                var req = base.GetWebRequest(address);
                req.Timeout = timeoutMs;
                var http = req as HttpWebRequest;
                if (http != null) http.ReadWriteTimeout = timeoutMs;
                return req;
            }
        }

        static void Apply(Release rel, string dataDir, bool devMode)
        {
            if (!HasUpdateFiles(rel))
            {
                if (IsSafeReleasePage(rel.HtmlUrl))
                    try { Process.Start(rel.HtmlUrl); } catch { }
                throw new Exception("이 릴리스에는 자동 업데이트용 파일(서명 포함)이 없습니다. 릴리스 페이지에서 직접 받아 주십시오.");
            }
            if (!IsSafeDownloadUrl(rel.ZipUrl) || !IsSafeDownloadUrl(rel.ShaUrl) || !IsSafeDownloadUrl(rel.SigUrl))
                throw new Exception("허용되지 않은 업데이트 다운로드 주소입니다.");

            string work = Path.Combine(Path.GetTempPath(), "UsageTracker-update-" + rel.Version.ToString(3));
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            try
            {
                string zip = Path.Combine(work, "update.zip");
                using (var wc = new TimeoutWebClient(30000))
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    wc.Headers[HttpRequestHeader.UserAgent] = UserAgent;
                    // 해시 파일과 서명을 먼저 받아 확인한다 (서명이 틀리면 zip은 받지도 않는다)
                    wc.Headers[HttpRequestHeader.UserAgent] = UserAgent;
                    byte[] shaFile = wc.DownloadData(rel.ShaUrl);
                    wc.Headers[HttpRequestHeader.UserAgent] = UserAgent;
                    string sig = Encoding.ASCII.GetString(wc.DownloadData(rel.SigUrl));
                    string expectedHash = CheckSignedHash(shaFile, sig, rel.ZipName);
                    wc.Headers[HttpRequestHeader.UserAgent] = UserAgent;
                    wc.DownloadFile(rel.ZipUrl, zip);
                    if (!string.Equals(expectedHash, Sha256(zip), StringComparison.OrdinalIgnoreCase))
                        throw new Exception("받은 파일의 확인 값(SHA-256)이 맞지 않습니다.");
                }

                string newExe = Path.Combine(work, "UsageTracker.exe"), newCfg = Path.Combine(work, "UsageTracker.exe.config");
                using (var za = ZipFile.OpenRead(zip))
                    foreach (var e in za.Entries)
                    {
                        if (string.Equals(e.Name, "UsageTracker.exe", StringComparison.OrdinalIgnoreCase)) e.ExtractToFile(newExe, true);
                        else if (string.Equals(e.Name, "UsageTracker.exe.config", StringComparison.OrdinalIgnoreCase)) e.ExtractToFile(newCfg, true);
                    }
                if (!File.Exists(newExe)) throw new Exception("받은 파일에 UsageTracker.exe가 없습니다.");
                string got = FileVersionInfo.GetVersionInfo(newExe).ProductVersion ?? "";
                if (!IsVersionMatch(got, rel.Version)) throw new Exception("받은 프로그램의 버전(" + got + ")이 릴리스와 다릅니다.");

                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                string exe = Path.Combine(dir, "UsageTracker.exe");
                Replace(exe, newExe, newCfg, dataDir, devMode);
            }
            finally
            {
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            }
        }

        /// <summary>기록 모드를 저장 후 끝내고, 실행 파일을 바꾼 뒤 다시 실행한다. 중간에 실패하면 원래대로 되돌린다.</summary>
        internal static void Replace(string exe, string newExe, string newCfg, string dataDir, bool devMode)
        {
            bool wasRunning = RecorderLink.Find(dataDir) != IntPtr.Zero;
            Recorder.CloseAndWait(10000);
            if (RecorderLink.Find(dataDir) != IntPtr.Zero) throw new Exception("기록 프로그램이 종료되지 않았습니다.");

            // 실행 중인 exe(이 프로세스, 열려 있는 통계 창)는 덮어쓸 수 없지만 이름은 바꿀 수 있다
            string old = exe + ".old";
            bool moved = false;
            try
            {
                try { if (File.Exists(old)) File.Delete(old); }
                catch { old = exe + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".old"; }
                File.Move(exe, old);
                moved = true;
                File.Copy(newExe, exe, false);
                if (newCfg != null && File.Exists(newCfg)) File.Copy(newCfg, exe + ".config", true);
            }
            catch
            {
                if (moved)
                    try { if (File.Exists(exe)) File.Delete(exe); File.Move(old, exe); } catch { }
                if (wasRunning && File.Exists(exe))
                    try { StartRecorder(exe, dataDir, devMode); } catch { }
                throw;
            }
            StartRecorder(exe, dataDir, devMode);
        }

        static void StartRecorder(string exe, string dataDir, bool devMode)
        {
            Process.Start(new ProcessStartInfo(exe, devMode ? "\"--data=" + dataDir + "\"" : "") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
        }

        static string Sha256(string file)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(file))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }
    }
}

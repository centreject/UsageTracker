using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UsageTracker
{
    /// <summary>WindowsApps 패키지 앱의 AppxManifest.xml에서 현지화된 표시 이름을 읽는다 (System.Xml 미사용).</summary>
    static class PackagedApps
    {
        /// <summary>WindowsApps 아래 패키지 앱이면 AppxManifest.xml의 DisplayName을 현지화해서 돌려준다.</summary>
        public static string ReadDisplayName(string path)
        {
            const string marker = @"\WindowsApps\";
            int i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int start = i + marker.Length;
            int end = path.IndexOf('\\', start);
            if (end < 0) return null;
            string fullName = path.Substring(start, end - start);           // 패키지 전체 이름 (폴더명)
            string manifest = Path.Combine(path.Substring(0, end), "AppxManifest.xml");
            if (!File.Exists(manifest)) return null;

            string xml = File.ReadAllText(manifest);
            string identity = Attr(xml, "<Identity", "Name");
            string display = Element(xml, "<Properties>", "DisplayName");
            if (string.IsNullOrEmpty(display)) return null;
            if (!display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return display;
            if (identity == null) return null;

            string res = display.Substring("ms-resource:".Length);
            string uri = res.StartsWith("//") ? "ms-resource:" + res
                       : res.StartsWith("/") ? "ms-resource://" + identity + res
                       : res.Contains("/") ? "ms-resource://" + identity + "/" + res
                       : "ms-resource://" + identity + "/Resources/" + res;
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString("@{" + fullName + "?" + uri + "}", sb, (uint)sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0)
                return sb.ToString();
            return null;
        }

        static string Attr(string xml, string tag, string attr)
        {
            int t = xml.IndexOf(tag, StringComparison.Ordinal);
            if (t < 0) return null;
            int close = xml.IndexOf('>', t);
            int a = xml.IndexOf(attr + "=\"", t, StringComparison.Ordinal);
            if (a < 0 || a > close) return null;
            a += attr.Length + 2;
            int e = xml.IndexOf('"', a);
            return e > a ? xml.Substring(a, e - a) : null;
        }

        static string Element(string xml, string parentTag, string name)
        {
            int p = xml.IndexOf(parentTag, StringComparison.Ordinal);
            if (p < 0) return null;
            int s = xml.IndexOf("<" + name + ">", p, StringComparison.Ordinal);
            if (s < 0) return null;
            s += name.Length + 2;
            int e = xml.IndexOf("</" + name + ">", s, StringComparison.Ordinal);
            return e > s ? xml.Substring(s, e - s).Trim() : null;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder outBuf, uint cch, IntPtr reserved);
    }
}

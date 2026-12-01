using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace UsageTracker.Ui
{
    /// <summary>앱 아이콘. exe에서 꺼내고, 못 꺼내면 기본 아이콘. 아이콘의 주된 색상(Hue)도 캐시한다.</summary>
    sealed class IconCache : IDisposable
    {
        readonly Dictionary<string, Image> cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, double> hues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        readonly int size;
        readonly Image fallback;

        public IconCache(int size)
        {
            this.size = size;
            fallback = Scale(SystemIcons.Application.ToBitmap());
        }

        public void Dispose()
        {
            foreach (var img in cache.Values)
                if (img != null && img != fallback) img.Dispose();
            cache.Clear();
            if (fallback != null) fallback.Dispose();
        }

        public Image Get(string key, string path)
        {
            Image img;
            if (cache.TryGetValue(key, out img)) return img;
            img = null;
            try
            {
                if (key == AppResolver.DesktopId) img = Scale(ShellIcon(34));              // shell32 34 = 바탕화면
                else if (key == "::hidden") img = Scale(ShellIcon(4));                     // shell32 4 = 폴더 (숨긴 앱 모음)
                else if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    using (var ico = Icon.ExtractAssociatedIcon(path)) img = Scale(ico.ToBitmap());
                }
            }
            catch { }
            if (img == null) img = fallback;
            cache[key] = img;
            return img;
        }

        /// <summary>
        /// 아이콘에서 가장 많이 쓰인 색의 색상(0–360°). 투명·흰색·회색·검정 픽셀은 빼고, 채도가 높은 픽셀을 10° 칸으로 모아
        /// 가장 큰 칸을 고른다. 색 있는 픽셀이 거의 없는 아이콘(메모장 같은 무채색)이면 NaN.
        /// </summary>
        public double DominantHue(string key, string path)
        {
            double h;
            if (hues.TryGetValue(key, out h)) return h;
            h = double.NaN;
            var bmp = Get(key, path) as Bitmap;
            if (bmp != null && bmp != fallback)
            {
                var bins = new double[36];
                double colorful = 0; int opaque = 0;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (c.A < 128) continue;
                        opaque++;
                        int mn = Math.Min(c.R, Math.Min(c.G, c.B)), mx = Math.Max(c.R, Math.Max(c.G, c.B));
                        float v = mx / 255f;
                        double sv = mx == 0 ? 0 : (mx - mn) / (double)mx;   // HSV 채도
                        if (sv < 0.35 || v < 0.25) continue;
                        double w = sv * v;
                        bins[(int)(c.GetHue() / 10) % 36] += w;
                        colorful += w;
                    }
                if (opaque > 0 && colorful >= opaque * 0.08)
                {
                    int best = 0;
                    for (int i = 1; i < 36; i++) if (bins[i] > bins[best]) best = i;
                    h = best * 10 + 5;
                }
            }
            hues[key] = h;
            return h;
        }

        Image Scale(Image src)
        {
            if (src == null) return null;
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, size, size);
            }
            src.Dispose();
            return bmp;
        }

        static Image ShellIcon(int index)
        {
            IntPtr large, small;
            if (ExtractIconEx(Path.Combine(Environment.SystemDirectory, "shell32.dll"), index, out large, out small, 1) == 0) return null;
            try { return Icon.FromHandle(large).ToBitmap(); }
            finally { DestroyIcon(large); DestroyIcon(small); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    }
}

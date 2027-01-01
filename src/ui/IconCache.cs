using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace UsageTracker.Ui
{
    /// <summary>
    /// exe에서 꺼낸 아이콘을 모아 두는 파일 (데이터 폴더의 icons.tsv, 화면 모드만 씀). 줄: 경로, 수정 시각, 크기, PNG(base64).
    /// 앱 색을 정하려면 지금까지 기록된 모든 앱의 아이콘이 필요한데, 창을 열 때마다 그 exe를 다 열면
    /// 백신이 하나씩 검사하느라 처음 열 때 몇 초씩 걸렸다. exe가 바뀐 앱만 다시 꺼낸다.
    /// </summary>
    sealed class IconStore
    {
        public const string FileName = "icons.tsv";

        sealed class Entry { public long Time, Size; public byte[] Png; }

        readonly string file;
        readonly ConcurrentDictionary<string, Entry> entries = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        bool changed;

        public IconStore(string dataDir)
        {
            file = Path.Combine(dataDir, FileName);
            try
            {
                if (!File.Exists(file)) return;
                foreach (var line in AtomicFile.ReadLinesShared(file))
                {
                    var p = line.Split('\t');
                    long time, size;
                    if (p.Length == 4 && long.TryParse(p[1], out time) && long.TryParse(p[2], out size))
                        entries[p[0]] = new Entry { Time = time, Size = size, Png = Convert.FromBase64String(p[3]) };
                }
            }
            catch { }   // 깨졌으면 읽은 데까지만 쓴다 (나머지는 다시 꺼내 새로 저장한다)
        }

        /// <summary>exe의 아이콘 (원래 크기). 파일이 없으면 null. 여러 스레드에서 불러도 된다.</summary>
        public Image Get(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            long time = fi.LastWriteTimeUtc.Ticks, size = fi.Length;
            Entry e;
            if (!entries.TryGetValue(path, out e) || e.Time != time || e.Size != size)
            {
                using (var ico = Icon.ExtractAssociatedIcon(path))
                using (var bmp = ico.ToBitmap())
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    entries[path] = e = new Entry { Time = time, Size = size, Png = ms.ToArray() };
                }
                changed = true;
            }
            return Image.FromStream(new MemoryStream(e.Png));
        }

        /// <summary>바뀐 것이 있으면 저장한다. paths(지금 앱 목록의 경로)에 없는 아이콘은 버린다.</summary>
        public void Save(IEnumerable<string> paths)
        {
            var keep = new HashSet<string>(paths.Where(p => p != null), StringComparer.OrdinalIgnoreCase);
            Entry gone;
            foreach (var k in entries.Keys) if (!keep.Contains(k)) changed |= entries.TryRemove(k, out gone);
            if (!changed) return;
            try
            {
                AtomicFile.WriteAllText(file, string.Concat(entries.Select(kv => kv.Key + "\t" + kv.Value.Time + "\t" + kv.Value.Size + "\t" + Convert.ToBase64String(kv.Value.Png) + "\r\n")));
                changed = false;
            }
            catch (Exception ex) { ErrorLog.Write("icons", ex); }
        }
    }

    /// <summary>앱 아이콘. exe에서 꺼내고, 못 꺼내면 기본 아이콘. 아이콘의 주된 색상(Hue)도 캐시한다.</summary>
    sealed class IconCache : IDisposable
    {
        // 앱 색을 정할 때 여러 스레드가 함께 쓴다 (AppColorIndex.Build)
        readonly ConcurrentDictionary<string, Image> cache = new ConcurrentDictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, double> hues = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        readonly int size;
        readonly IconStore store;
        readonly Image fallback;

        public IconCache(int size, IconStore store)
        {
            this.size = size;
            this.store = store;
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
                else if (!string.IsNullOrEmpty(path)) img = Scale(store.Get(path));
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

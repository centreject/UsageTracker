using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace UsageTracker.Ui
{
    enum Period { Day, Week, Month, Year }

    /// <summary>기간 범위·이동·표시 문자열 계산 (WinForms 비의존, 자체 시험 가능).</summary>
    static class PeriodCalc
    {
        public static void Range(Period period, DateTime anchor, out DateTime from, out DateTime to)
        {
            switch (period)
            {
                case Period.Week:
                    int diff = ((int)anchor.DayOfWeek + 6) % 7;   // 월요일 시작
                    from = anchor.Date.AddDays(-diff); to = from.AddDays(7); break;
                case Period.Month:
                    from = new DateTime(anchor.Year, anchor.Month, 1); to = from.AddMonths(1); break;
                case Period.Year:
                    from = new DateTime(anchor.Year, 1, 1); to = from.AddYears(1); break;
                default:
                    from = anchor.Date; to = from.AddDays(1); break;
            }
        }

        public static bool IsCurrent(Period period, DateTime anchor, DateTime now)
        {
            DateTime from, to;
            Range(period, anchor, out from, out to);
            return now >= from && now < to;
        }

        public static DateTime Move(Period period, DateTime anchor, int dir, DateTime today)
        {
            switch (period)
            {
                case Period.Week: anchor = anchor.AddDays(7 * dir); break;
                case Period.Month: anchor = anchor.AddMonths(dir); break;
                case Period.Year: anchor = anchor.AddYears(dir); break;
                default: anchor = anchor.AddDays(dir); break;
            }
            return anchor > today ? today : anchor;
        }

        public static string Text(Period period, DateTime from, DateTime to, DateTime today)
        {
            var ko = CultureInfo.GetCultureInfo("ko-KR");
            switch (period)
            {
                case Period.Week:
                    var last = to.AddDays(-1);
                    string end = last.Month == from.Month ? last.Day + "일" : last.Month + "월 " + last.Day + "일";
                    return from.ToString("yyyy년 M월 d일", ko) + " – " + end;
                case Period.Month: return from.ToString("yyyy년 M월", ko);
                case Period.Year: return from.ToString("yyyy년", ko);
                default:
                    return from.ToString("yyyy년 M월 d일 (ddd)", ko) + (from == today ? " · 오늘" : "");
            }
        }

        public static string FormatEdge(DateTime t, DateTime periodStart, bool isDay)
        {
            if (!isDay) return t.ToString("M월 d일 HH:mm", CultureInfo.InvariantCulture);
            if (t >= periodStart.Date.AddDays(1) && t.TimeOfDay == TimeSpan.Zero) return "24:00";
            return t.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// 앱별 고정 팔레트 색 배정. 처음 기록된 순서대로 아직 덜 쓰인 팔레트 색 중 아이콘 주된 색(Hue)에 가장 가까운 것을 고른다.
    /// 기준 팔레트로 슬롯 번호만 기억하므로 다크·라이트 전환에도 같은 번호를 유지한다.
    /// </summary>
    sealed class AppColorIndex
    {
        Dictionary<string, int> index;

        public void Sync(AppCatalog catalog)
        {
            if (index == null || index.Count != catalog.Info.Count) { index = null; return; }
            foreach (var id in catalog.Info.Keys) if (!index.ContainsKey(id)) { index = null; return; }
        }

        public Color ColorOf(string key, string hiddenKey, AppCatalog catalog, Theme theme, Func<string, double> hueOf)
        {
            if (key == hiddenKey) return theme.Subtle;
            if (AppCatalog.IsGroup(key))
            {
                // 묶음은 가장 먼저 기록된 앱의 색
                string first = null; int best = int.MaxValue;
                foreach (var m in catalog.Members(key)) { int s = catalog.SlotOf(m); if (s < best) { best = s; first = m; } }
                if (first != null) key = first;
            }
            if (index == null) Build(catalog, hueOf);
            int idx;
            return index.TryGetValue(key, out idx) ? theme.Palette[idx] : theme.SlotColor(catalog.SlotOf(key));
        }

        void Build(AppCatalog catalog, Func<string, double> hueOf)
        {
            // 저장해 둔 아이콘이 없는 처음 한 번은 exe마다 백신 검사를 기다리므로 여러 개를 동시에 (68개: 하나씩 약 10초, 동시에 약 2초)
            var hues = catalog.Info.Keys.AsParallel().Select(id => new { id, hue = hueOf(id) }).ToDictionary(x => x.id, x => x.hue, StringComparer.OrdinalIgnoreCase);
            index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // 위에서 기다리는 동안 Sync가 끼어들어 비워도 되게 여기서 만든다
            var palette = Theme.ReferencePalette;
            var uses = new int[palette.Length];
            foreach (var id in catalog.Info.Keys.OrderBy(k => catalog.SlotOf(k)))
            {
                double hue = hues[id];
                int least = uses.Min(), best = -1; double bestD = double.MaxValue;
                for (int i = 0; i < palette.Length; i++)
                {
                    if (uses[i] != least) continue;
                    double d = double.IsNaN(hue) ? i : HueDistance(hue, palette[i].GetHue());
                    if (d < bestD) { bestD = d; best = i; }
                }
                uses[best]++;
                index[id] = best;
            }
        }

        internal static double HueDistance(double a, double b)
        {
            double d = Math.Abs(a - b) % 360;
            return d > 180 ? 360 - d : d;
        }
    }
}

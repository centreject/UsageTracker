using System.Drawing;

namespace UsageTracker.Ui
{
    /// <summary>화면 색과 라이트·다크 팔레트.</summary>
    sealed class Theme
    {
        public Color Back, Panel, Text, Subtle, Border, Grid, Accent, Track;
        public bool Dark;

        /// <summary>화면 확인용 강제 지정 (--theme=dark|light). null이면 시스템 설정.</summary>
        public static string Forced;

        /// <summary>Windows 설정(앱 모드: 라이트/다크)을 따른다.</summary>
        public static Theme FromSystem()
        {
            if (Forced == "dark") return DarkTheme();
            if (Forced == "light") return Light();
            return SystemUsesDark() ? DarkTheme() : Light();
        }

        public static bool SystemUsesDark()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = key == null ? null : key.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        public static Theme DarkTheme()
        {
            return new Theme
            {
                Dark = true,
                Back = Hex(0x1a1a19), Panel = Hex(0x232322), Text = Hex(0xf0efec),
                Subtle = Hex(0xc3c2b7), Border = Hex(0x383835),
                Grid = Hex(0x2c2c2a), Accent = Hex(0x3987e5), Track = Hex(0x2c2c2a)
            };
        }

        public static Theme Light()
        {
            return new Theme
            {
                Back = Hex(0xfcfcfb), Panel = Hex(0xf9f9f7), Text = Hex(0x0b0b0b),
                Subtle = Hex(0x52514e), Border = Hex(0xe1e0d9),
                Grid = Hex(0xe1e0d9), Accent = Hex(0x2a78d6), Track = Hex(0xf0efec)
            };
        }

        // 검증된 8색 범주 팔레트 (색각 이상 구분 확인된 순서). 앱마다 처음 기록된 순서로 고정 배정한다
        // (색은 순위가 아니라 앱을 따라간다). 9번째부터는 다시 돌므로 범례·툴팁이 항상 이름을 함께 보여 준다.
        static readonly Color[] LightPalette =
        {
            Hex(0x2a78d6), Hex(0xeb6834), Hex(0x1baf7a), Hex(0xeda100), Hex(0xe87ba4), Hex(0x008300), Hex(0x6250d6), Hex(0xe34948)
        };
        static readonly Color[] DarkPalette =
        {
            Hex(0x3987e5), Hex(0xd95926), Hex(0x199e70), Hex(0xc98500), Hex(0xd55181), Hex(0x0ca30c), Hex(0x9085e9), Hex(0xe66767)
        };

        static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        /// <summary>앱 구별용 색 목록 (테마별).</summary>
        public Color[] Palette { get { return Dark ? DarkPalette : LightPalette; } }

        /// <summary>색 슬롯 배정 기준 팔레트 (라이트·다크 전환에도 슬롯이 바뀌지 않도록 고정).</summary>
        public static Color[] ReferencePalette { get { return LightPalette; } }

        /// <summary>색 슬롯 번호(처음 기록된 순서)로 색을 고른다.</summary>
        public Color SlotColor(int slot)
        {
            var p = Dark ? DarkPalette : LightPalette;
            return p[((slot % p.Length) + p.Length) % p.Length];
        }
    }
}

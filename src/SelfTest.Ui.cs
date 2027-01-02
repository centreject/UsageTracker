using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UsageTracker
{
    static partial class SelfTest
    {
        /// <summary>배율이 다른 모니터로 옮길 때 Windows가 보내는 메시지를 보낸다.</summary>
        static void ChangeDpi(Form f, int dpi)
        {
            double k = (double)dpi / f.DeviceDpi;
            var r = new Native.RECT { Left = f.Left, Top = f.Top, Right = f.Left + (int)Math.Round(f.Width * k), Bottom = f.Top + (int)Math.Round(f.Height * k) };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(r));
            try { Marshal.StructureToPtr(r, p, false); Native.SendMessage(f.Handle, 0x02E0 /*WM_DPICHANGED*/, (IntPtr)(dpi | dpi << 16), p); }
            finally { Marshal.FreeHGlobal(p); }
        }

        static void T90_Scaling()
        {
            Same("실행 파일의 대상 프레임워크 표시", ".NETFramework,Version=v4.8", AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName ?? "없음");
            using (var f = new Form())
            {
                Near("창의 배율은 Windows가 알려 주는 값", Native.GetDpiForWindow(f.Handle), f.DeviceDpi, 0);
                float size = f.Font.Size;
                int dpi = f.DeviceDpi;
                ChangeDpi(f, dpi * 3 / 2);
                Near("배율이 다른 모니터로 옮기면 따라감", dpi * 3 / 2, f.DeviceDpi, 0);
                Near("글꼴도 커짐", size * 1.5, f.Font.Size, 0.1);
                ChangeDpi(f, dpi);
                Near("돌아오면 원래대로", size, f.Font.Size, 0.1);
            }
        }

        static void T91_WindowScaling()
        {
            var screen = new Rectangle(0, 0, 1920, 1032);
            True("작은 창은 그대로", Ui.UiScale.Inside(new Rectangle(100, 50, 800, 600), screen) == new Rectangle(100, 50, 800, 600));
            True("화면보다 큰 창은 줄임", Ui.UiScale.Inside(new Rectangle(150, -54, 1620, 1140), screen) == new Rectangle(150, 0, 1620, 1032));
            True("벗어난 창은 안으로", Ui.UiScale.Inside(new Rectangle(900, 400, 1350, 950), new Rectangle(0, 0, 2560, 1380)) == new Rectangle(900, 400, 1350, 950)
                && Ui.UiScale.Inside(new Rectangle(1500, 400, 1350, 950), new Rectangle(0, 0, 2560, 1300)) == new Rectangle(1210, 350, 1350, 950));

            using (var s = new Ui.ThinSplit { Dock = DockStyle.None, Size = new Size(1000, 300) })
            {
                s.SetRight(300);
                s.Width = 60;       // 창을 최소화한 동안
                s.Scale(new SizeF(1.5f, 1.5f));
                s.Width = 1500;
                Near("오른쪽 칸은 자리가 없던 동안에도 폭을 기억하고 배율을 따라감", 450, s.Panel2.Width, 1);
                s.Scale(new SizeF(0.5f, 0.5f));
                s.Width = 800;
                Near("경계가 1픽셀이어도 절반으로 줄일 수 있음", 225, s.Panel2.Width, 1);
            }

            string dir = NewDir(), ini = Path.Combine(dir, "ui.ini");
            // 1.0.2가 남긴 것: 배율이 없다. Windows는 창을 화면보다 크게 두지 않으므로 GitHub의 시험용 화면(1024×768)에서도 1.25배가 들어가는 크기로 한다
            File.WriteAllText(ini, "x=10\r\ny=10\r\nw=800\r\nh=600\r\nsplit=500\r\n");
            using (var f = new Ui.MainForm(dir) { DevMode = true, ShowInTaskbar = false })
            {
                Near("전 버전에서 저장한 창 크기는 배율만큼 키움", 800 * f.DeviceDpi / 96.0, f.Width, 1);
                MoveAndBack(f);
            }
            var saved = Ui.UiPrefs.Load(dir);
            True("창 크기와 함께 배율을 저장", saved.Dpi >= 96 && Math.Abs(saved.W - 800 * saved.Dpi / 96.0) <= 2);
            using (var f = new Ui.SettingsForm(Ui.Theme.FromSystem(), dir, true) { ShowInTaskbar = false }) MoveAndBack(f);
        }

        /// <summary>창을 1.25배 배율의 모니터로 옮겼다가 되돌린다: 옮긴 동안 같은 비율로 커지고, 돌아오면 모든 칸이 원래 크기여야 한다.</summary>
        static void MoveAndBack(Ui.ThemedForm f)
        {
            string name = f.GetType().Name + " ";
            f.FitToScreen = false;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-6000, -6000);
            f.Show();
            Application.DoEvents();
            int dpi = f.DeviceDpi;
            var sizes = new List<Dictionary<string, double[]>>();
            var errors = new List<string>();
            System.Threading.ThreadExceptionEventHandler onError = (s, e) => errors.Add(e.Exception.ToString());
            Application.ThreadException += onError;
            foreach (int next in new[] { dpi, dpi * 5 / 4, dpi, dpi / 2, dpi })      // 절반: 200% 화면에서 연 창을 100% 화면으로
            {
                if (next != f.DeviceDpi) f.MatchMonitor(next);
                Application.DoEvents();
                Near(name + "배율", next, f.DeviceDpi, 0);
                sizes.Add(new Dictionary<string, double[]>());
                Sizes(f, "", sizes[sizes.Count - 1]);
            }
            var wrong = new List<string>();
            foreach (var kv in sizes[0])
            {
                double[] moved, now;
                if (!sizes[1].TryGetValue(kv.Key, out moved) || !sizes[2].TryGetValue(kv.Key, out now)) { wrong.Add(kv.Key + " 없어짐"); continue; }
                for (int i = 0; i < now.Length; i++)
                    if (Math.Abs(now[i] - kv.Value[i]) > (i == 4 ? 0.1 : 4)) { wrong.Add(kv.Key + "[" + i + "] " + kv.Value[i] + " " + now[i]); break; }
                // 글자는 배율대로 넓어지지 않는다
                bool text = kv.Key.Substring(kv.Key.LastIndexOf('/')).Contains("Label");
                double want = kv.Value[2] * 1.25;
                if (kv.Key.LastIndexOf('/') == 0) want = Math.Min(want, SystemInformation.MaxWindowTrackSize.Width);      // 창 자체
                if (Math.Abs(moved[4] - kv.Value[4] * 1.25) > 0.1 || !text && kv.Value[2] > 200 && Math.Abs(moved[2] - want) > kv.Value[2] * 0.05)
                    wrong.Add("옮긴 동안 " + kv.Key + " 폭 " + kv.Value[2] + " " + moved[2] + ", 글꼴 " + kv.Value[4] + " " + moved[4]);
            }
            Same(name + "칸 " + sizes[0].Count + "개", "", string.Join(" | ", wrong));
            Application.ThreadException -= onError;
            Same(name + "오류", "", string.Join(" | ", errors));
            if (f.AutoSize) True(name + "옮길 때의 크기가 최소 크기로 남지 않음", f.MinimumSize.IsEmpty);
            f.Close();
        }

        /// <summary>보이는 컨트롤의 자리와 글꼴 크기.</summary>
        static void Sizes(Control c, string path, Dictionary<string, double[]> result)
        {
            path += "/" + c.GetType().Name + (c.Parent == null ? "" : c.Parent.Controls.GetChildIndex(c).ToString());
            bool top = c.Parent == null;
            result[path] = new double[] { top ? 0 : c.Left, top ? 0 : c.Top, c.Width, c.Height, c.Font.SizeInPoints };
            foreach (Control child in c.Controls) if (child.Visible) Sizes(child, path, result);
        }
    }
}

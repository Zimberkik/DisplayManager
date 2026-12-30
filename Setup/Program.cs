using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DisplayManagerSetup
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.Run(new SetupForm());
        }
    }

    internal static class C
    {
        public static readonly Color Bg = Color.FromArgb(15, 17, 21);
        public static readonly Color Border = Color.FromArgb(38, 43, 51);
        public static readonly Color Text = Color.FromArgb(232, 234, 237);
        public static readonly Color Muted = Color.FromArgb(138, 145, 156);
        public static readonly Color Accent = Color.FromArgb(76, 141, 255);
        public static readonly Color AccentHover = Color.FromArgb(110, 165, 255);
        public static readonly Color AccentDown = Color.FromArgb(52, 120, 235);
        public static readonly Color Green = Color.FromArgb(61, 220, 132);
        public static readonly Color Red = Color.FromArgb(255, 92, 92);
        public static readonly Color Orange = Color.FromArgb(255, 181, 71);
        public static readonly Color Btn = Color.FromArgb(35, 40, 48);
        public static readonly Color BtnHover = Color.FromArgb(43, 49, 59);
        public static readonly Color Outline = Color.FromArgb(43, 49, 59);

        public static readonly Font FHead = new Font("Segoe UI", 11.5f, FontStyle.Bold);
        public static readonly Font FSub = new Font("Segoe UI", 7.5f, FontStyle.Regular);
        public static readonly Font FBtn = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        public static readonly Font FBody = new Font("Segoe UI", 8.5f, FontStyle.Regular);
    }

    internal sealed class AccentButton : Control
    {
        private bool _hover, _down;
        public AccentButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = C.FBtn;
            Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = !Enabled ? Color.FromArgb(40, 45, 55)
                : (_down ? C.AccentDown : (_hover ? C.AccentHover : C.Accent));
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var p = Round(r, 8))
            using (var b = new SolidBrush(fill))
                g.FillPath(b, p);
            TextRenderer.DrawText(g, Text, Font, r, Enabled ? Color.White : C.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class SetupForm : Form
    {
        private const int Pad = 20;
        private const int W = 540;

        private readonly string[] _steps =
        {
            "Закрыть запущенную копию",
            "Создать папку установки",
            "Распаковать DisplayManager.exe",
            "Ярлык на рабочем столе",
            "Ярлык в меню «Пуск»",
            "Автозапуск при входе в систему",
            "Запустить приложение"
        };

        private readonly Label[] _labels;
        private AccentButton _btn;
        private Label _status;
        private bool _done;
        private int _y = 108;

        private static string InstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "DisplayManager");
            }
        }

        private static string TargetExe { get { return Path.Combine(InstallDir, "DisplayManager.exe"); } }

        public SetupForm()
        {
            Text = "DisplayManager — установка";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(W, 400);
            BackColor = C.Bg;
            Font = C.FBody;
            DoubleBuffered = true;

            var title = new Label
            {
                Text = "DisplayManager",
                Font = C.FHead,
                ForeColor = C.Accent,
                AutoSize = true,
                Location = new Point(Pad, 14)
            };
            Controls.Add(title);

            var sub = new Label
            {
                Text = "установка · ярлыки · автозапуск",
                Font = C.FSub,
                ForeColor = C.Muted,
                AutoSize = true,
                Location = new Point(Pad + 148, 19)
            };
            Controls.Add(sub);

            var closeGray = new Label { Text = "✕", ForeColor = C.Muted, Font = C.FBtn, Bounds = new Rectangle(W - 40, 14, 24, 24), TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
            closeGray.Click += (s, e) => Close();
            Controls.Add(closeGray);

            var pathLabel = new Label
            {
                Text = "Папка: " + InstallDir,
                Font = C.FSub,
                ForeColor = C.Muted,
                AutoSize = false,
                Bounds = new Rectangle(Pad, 52, W - Pad * 2, 16)
            };
            Controls.Add(pathLabel);

            Controls.Add(new Panel
            {
                BackColor = C.Border,
                Bounds = new Rectangle(Pad, 74, W - Pad * 2, 1)
            });

            _labels = new Label[_steps.Length];
            for (int i = 0; i < _steps.Length; i++)
            {
                var l = new Label
                {
                    Text = "○  " + _steps[i],
                    Font = C.FBody,
                    ForeColor = C.Muted,
                    AutoSize = false,
                    Bounds = new Rectangle(Pad, _y, W - Pad * 2, 20)
                };
                Controls.Add(l);
                _labels[i] = l;
                _y += 22;
            }

            _status = new Label
            {
                Text = "",
                Font = C.FSub,
                ForeColor = C.Muted,
                AutoSize = false,
                Bounds = new Rectangle(Pad, _y + 4, W - Pad * 2, 30)
            };
            Controls.Add(_status);

            _btn = new AccentButton { Text = "Установить", Bounds = new Rectangle(W - 172, 400 - 50, 152, 34) };
            _btn.Click += (s, e) => OnMainClick();
            Controls.Add(_btn);

            var exit = new AccentButton { Text = "Закрыть", Bounds = new Rectangle(Pad, 400 - 50, 108, 34) };
            exit.BackColor = C.Btn;
            exit.Click += (s, e) => Close();
            Controls.Add(exit);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(C.Outline, 2f))
                e.Graphics.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }

        private void OnMainClick()
        {
            if (_done) { Close(); return; }
            _btn.Enabled = false;
            _btn.Text = "Установка…";
            Task.Run(() => DoInstall());
        }

        private void Mark(int index, bool ok, string detail)
        {
            if (InvokeRequired) { BeginInvoke(new Action<int, bool, string>(Mark), index, ok, detail); return; }
            var l = _labels[index];
            l.Text = (ok ? "✓  " : "✕  ") + _steps[index] + (string.IsNullOrEmpty(detail) ? "" : "   — " + detail);
            l.ForeColor = ok ? C.Green : C.Red;
        }

        private void Status(string text, Color color)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string, Color>(Status), text, color); return; }
            _status.Text = text;
            _status.ForeColor = color;
        }

        private void DoInstall()
        {
            try
            {
                // 1. закрыть запущенную копию
                try
                {
                    foreach (var p in Process.GetProcessesByName("DisplayManager"))
                    {
                        try { p.Kill(); p.WaitForExit(3000); } catch { }
                    }
                    Mark(0, true, "");
                }
                catch (Exception ex) { Mark(0, false, ex.Message); }

                // 2. папка
                try
                {
                    Directory.CreateDirectory(InstallDir);
                    Mark(1, true, InstallDir);
                }
                catch (Exception ex) { Mark(1, false, ex.Message); }

                // 3. распаковка
                try
                {
                    var asm = Assembly.GetExecutingAssembly();
                    using (var src = asm.GetManifestResourceStream("DisplayManager.exe"))
                    {
                        if (src == null) throw new Exception("ресурс DisplayManager.exe не найден в установщике");
                        using (var dst = new FileStream(TargetExe, FileMode.Create, FileAccess.Write, FileShare.None))
                            src.CopyTo(dst);
                    }
                    Mark(2, true, "");
                }
                catch (Exception ex) { Mark(2, false, ex.Message); }

                // 4. ярлык на рабочем столе
                try
                {
                    string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DisplayManager.lnk");
                    MakeShortcut(lnk);
                    Mark(3, true, "");
                }
                catch (Exception ex) { Mark(3, false, ex.Message); }

                // 5. ярлык в меню Пуск
                try
                {
                    string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DisplayManager.lnk");
                    MakeShortcut(lnk);
                    Mark(4, true, "");
                }
                catch (Exception ex) { Mark(4, false, ex.Message); }

                // 6. автозапуск — ставит само приложение при первом старте:
                //    из повышенного процесса задача с HighestAvailable создаться не может (Access denied)
                try
                {
                    File.WriteAllText(Path.Combine(InstallDir, "autostart.flag"), DateTime.Now.ToString("o"));
                    Mark(5, true, "поставит приложение при старте");
                }
                catch (Exception ex) { Mark(5, false, ex.Message); }

                // 7. запуск
                try
                {
                    if (File.Exists(TargetExe))
                        Process.Start(new ProcessStartInfo(TargetExe)
                        {
                            UseShellExecute = true,
                            WorkingDirectory = InstallDir
                        });
                    Mark(6, true, "");
                }
                catch (Exception ex) { Mark(6, false, ex.Message); }

                Status("Готово. Программа уже в трее.", C.Green);
                if (InvokeRequired)
                    BeginInvoke(new Action(() => { _btn.Text = "Готово"; _btn.Enabled = true; _done = true; }));
            }
            catch (Exception ex)
            {
                Status("Ошибка установки: " + ex.Message, C.Red);
                if (InvokeRequired)
                    BeginInvoke(new Action(() => { _btn.Text = "Повторить"; _btn.Enabled = true; }));
            }
        }

        private static void MakeShortcut(string lnkPath)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) throw new Exception("WScript.Shell недоступен");
            dynamic shell = Activator.CreateInstance(t);
            dynamic lnk = shell.CreateShortcut(lnkPath);
            lnk.TargetPath = TargetExe;
            lnk.WorkingDirectory = InstallDir;
            lnk.IconLocation = TargetExe + ",0";
            lnk.Description = "DisplayManager — топология мониторов и пресеты";
            lnk.WindowStyle = 1;
            lnk.Save();
        }

        private static int Run(string file, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetTempPath()
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(20000);
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }
}

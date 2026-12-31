using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DisplayManager
{
    /// <summary>
    /// Окно настроек: сетка 2×3 из шести одинаковых блоков на тёмном фоне.
    /// Действия — только хоткеями, в интерфейсе кнопок-действий нет.
    ///
    /// DPI: все размеры заданы в логических пикселях (96 dpi) и умножаются на _s.
    /// _s = DPI монитора, но не больше, чем нужно, чтобы окно влезло в его рабочую
    /// область — поэтому при переносе окна на другой монитор раскладка не ломается.
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        // ---- логический макет (96 dpi)
        private const int DesignW = 1214;
        private const int DesignH = 956;
        private const int MarginX = 20;
        private const int BlockW = 580;
        private const int BlockH = 258;
        private const int GapX = 14;
        private const int GapY = 14;
        private const int TopY = 10;
        private const int Pad = 14;
        private const int HeaderH = 72;
        private const int FooterH = 52;

        private float _s = 1f;
        private float _dpi = 1f;   // DeviceDpi / 96 — на столько Windows сама растягивает шрифты

        private Panel _header;
        private Panel _content;
        private Panel _footer;
        private Label _status;

        private Panel _cur;   // текущий блок
        private int _y;       // курсор внутри блока

        private readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();

        public SettingsForm()
        {
            Text = "DisplayManager";
            Icon = TrayIconFactory.Create(32);   // значок в панели задач — тот же, что в трее
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            Padding = new Padding(2);
            TopMost = false;
            ShowInTaskbar = true;

            _s = ComputeScale();
            BuildAll();
            CenterOnScreen();
        }

        // ------------------------------------------------------------- DPI

        private float ComputeScale()
        {
            _dpi = DeviceDpi / 96f;
            Screen scr = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            Rectangle wa = scr.WorkingArea;
            float fitW = wa.Width / (float)DesignW * 0.96f;
            float fitH = wa.Height / (float)DesignH * 0.96f;
            float s = Math.Min(_dpi, Math.Min(fitW, fitH));
            return Math.Max(0.75f, s);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            float oldS = _s, oldD = _dpi;
            _s = ComputeScale();
            if (Math.Abs(_s - oldS) < 0.005f && Math.Abs(_dpi - oldD) < 0.005f) return;

            // не прыгаем в центр — держим левый верхний угол там, где окно тащили
            Point keep = Location;
            BuildAll();

            Screen scr = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            Rectangle wa = scr.WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(keep.X, wa.Right - Width));
            int y = Math.Max(wa.Top, Math.Min(keep.Y, wa.Bottom - Height));
            Location = new Point(x, y);
        }

        private int P(float v) => (int)Math.Round(v * _s);

        private Font F(float pt, FontStyle style = FontStyle.Regular)
        {
            string key = pt.ToString("0.##") + "|" + (int)style;
            Font f;
            if (!_fonts.TryGetValue(key, out f))
            {
                // Windows уже растягивает шрифты под DPI монитора, поэтому делим на _dpi:
                // иначе текст растёт дважды и вылезает из кнопок.
                float size = Math.Max(1f, pt * _s / _dpi);
                f = new Font("Segoe UI", size, style, GraphicsUnit.Point);
                _fonts[key] = f;
            }
            return f;
        }

        private void DropFonts()
        {
            foreach (var f in _fonts.Values) { try { f.Dispose(); } catch { } }
            _fonts.Clear();
        }

        private void CenterOnScreen()
        {
            Screen scr = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            Rectangle wa = scr.WorkingArea;
            int x = wa.Left + (wa.Width - Width) / 2;
            int y = wa.Top + (wa.Height - Height) / 2;
            Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
        }

        // ------------------------------------------------------------- каркас

        private void BuildAll()
        {
            SuspendLayout();
            foreach (Control c in Controls.Cast<Control>().ToArray()) c.Dispose();
            Controls.Clear();
            DropFonts();

            _header = new Panel { Dock = DockStyle.Top, Height = P(HeaderH), BackColor = Theme.Bg };
            _footer = new Panel { Dock = DockStyle.Bottom, Height = P(FooterH), BackColor = Theme.Bg };
            _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };

            Controls.Add(_content);
            Controls.Add(_footer);
            Controls.Add(_header);

            BuildHeader();
            BuildFooter();

            ClientSize = new Size(P(DesignW), P(DesignH));
            ReloadAll();
            ResumeLayout();
        }

        private void BuildHeader()
        {
            // логотип слева от названия — та же картинка, что в трее
            var logo = new PictureBox
            {
                Image = TrayIconFactory.Logo(),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent,
                Bounds = new Rectangle(P(MarginX), P(12), P(44), P(44))
            };
            _header.Controls.Add(logo);

            int textX = P(MarginX + 44 + 12);

            var title = new Label
            {
                Text = "DisplayManager",
                Font = F(15f, FontStyle.Bold),
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(textX, P(13))
            };
            _header.Controls.Add(title);

            var sub = new Label
            {
                Text = "мониторы · пресеты · курсор · хоткеи",
                Font = F(8.5f),
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(textX, title.Top + title.PreferredSize.Height + P(2))
            };
            _header.Controls.Add(sub);
            sub.BringToFront();

            var close = new FlatButton
            {
                Text = "✕",
                Danger = true,
                Font = F(9f, FontStyle.Bold),
                Bounds = new Rectangle(P(DesignW) - P(52), P(16), P(34), P(30))
            };
            close.Click += (s, e) => Hide();
            _header.Controls.Add(close);

            Point start = Point.Empty;
            bool dragging = false;
            MouseEventHandler down = (s, e) => { dragging = true; start = e.Location; };
            MouseEventHandler move = (s, e) =>
            {
                if (!dragging) return;
                Location = new Point(Location.X + e.X - start.X, Location.Y + e.Y - start.Y);
            };
            MouseEventHandler up = (s, e) => dragging = false;

            _header.MouseDown += down; _header.MouseMove += move; _header.MouseUp += up;
            title.MouseDown += down; title.MouseMove += move; title.MouseUp += up;
            logo.MouseDown += down; logo.MouseMove += move; logo.MouseUp += up;
            sub.MouseDown += down; sub.MouseMove += move; sub.MouseUp += up;
        }

        private void BuildFooter()
        {
            _status = new Label
            {
                Text = "",
                Font = F(8.5f),
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = false,
                Bounds = new Rectangle(P(MarginX), P(16), P(DesignW) - P(MarginX) * 2 - P(160), P(24)),
                TextAlign = ContentAlignment.MiddleLeft
            };
            _footer.Controls.Add(_status);

            var hide = new FlatButton
            {
                Text = "Закрыть",
                Accent = true,
                Font = F(9f, FontStyle.Bold),
                Bounds = new Rectangle(P(DesignW) - P(MarginX) - P(120), P(12), P(120), P(30))
            };
            hide.Click += (s, e) => Hide();
            _footer.Controls.Add(hide);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(Theme.Outline, 2f))
                e.Graphics.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000; // WS_MINIMIZEBOX
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_SYSCOMMAND = 0x0112;
            const int SC_MINIMIZE = 0xF020;
            if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
            {
                WindowState = FormWindowState.Minimized;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Hide();
            base.OnKeyDown(e);
        }

        // ------------------------------------------------------------- блоки

        private sealed class BlockPanel : Panel
        {
            public int Radius = 8;

            public BlockPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
                BackColor = Theme.Bg;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
                using (var pen = new Pen(Theme.Border))
                    e.Graphics.DrawPath(pen, path);
            }
        }

        internal static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var path = new GraphicsPath();
            float d = rad * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Маленькая круглая кнопка «i» — открывает гайд.</summary>
        private sealed class InfoButton : Control
        {
            private bool _hover;

            public InfoButton()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.ResizeRedraw | ControlStyles.UserPaint |
                         ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color c = _hover ? Theme.Accent : Theme.Muted;
                using (var pen = new Pen(c, Math.Max(1f, Height * 0.07f)))
                    g.DrawEllipse(pen, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                TextRenderer.DrawText(g, "i", Font, ClientRectangle, c,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        private Panel BeginBlock(int col, int row, string caption)
        {
            int x = P(MarginX) + col * (P(BlockW) + P(GapX));
            int y = P(TopY) + row * (P(BlockH) + P(GapY));

            var box = new BlockPanel { Bounds = new Rectangle(x, y, P(BlockW), P(BlockH)), Radius = P(9) };
            _content.Controls.Add(box);

            var t = new Label
            {
                Text = caption.ToUpperInvariant(),
                Font = F(8f, FontStyle.Bold),
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(P(Pad), P(Pad))
            };
            box.Controls.Add(t);

            _cur = box;
            _y = P(Pad) + t.PreferredSize.Height + P(8);
            return box;
        }

        private int InnerW => _cur.Width - P(Pad) * 2;

        private Panel Row(int h)
        {
            var p = new Panel
            {
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(h)),
                BackColor = Theme.Bg
            };
            _cur.Controls.Add(p);
            _y += P(h) + P(6);
            return p;
        }

        private Label Lbl(Control parent, string text, Font font, Color color, int x, int y, int maxW)
        {
            var l = new Label
            {
                Text = text ?? "",
                Font = font,
                ForeColor = color,
                BackColor = Color.Transparent,
                AutoSize = true,
                MaximumSize = new Size(Math.Max(P(60), maxW), 0),
                Location = new Point(x, y)
            };
            parent.Controls.Add(l);
            return l;
        }

        private void SetStatus(string text, bool ok = true)
        {
            if (_status == null) return;
            _status.Text = text;
            _status.ForeColor = ok ? Theme.Green : Theme.Red;
        }

        // ------------------------------------------------------------- перестроение

        internal void ReloadAll()
        {
            if (_content == null || _content.IsDisposed) return;
            _content.SuspendLayout();
            foreach (Control c in _content.Controls.Cast<Control>().ToArray()) c.Dispose();
            _content.Controls.Clear();

            var monitors = Monitors();
            var primary = DisplayService.FindPrimary(monitors);

            BuildMonitorsBlock(monitors, primary);
            BuildPresetsBlock();
            BuildImagesBlock(monitors, primary);
            BuildHotkeysBlock();
            BuildMiscBlock();
            BuildStatusBlock(monitors, primary);

            _content.ResumeLayout();
        }

        internal void ReloadMonitors() { ReloadAll(); }

        private List<MonitorInfo> Monitors()
        {
            try { return DisplayService.GetActiveMonitors(); }
            catch (Exception ex) { Log.Error("GetActiveMonitors", ex); return new List<MonitorInfo>(); }
        }

        // ------------------------------------------------------------- 1. мониторы

        private void BuildMonitorsBlock(List<MonitorInfo> monitors, MonitorInfo primary)
        {
            BeginBlock(0, 0, "Мониторы");

            if (monitors.Count == 0)
            {
                Lbl(_cur, "Не удалось прочитать конфигурацию дисплеев", F(9f), Theme.Red, P(Pad), _y, InnerW);
                return;
            }

            foreach (var m in monitors)
            {
                bool isMain = primary != null && m.TargetId == primary.TargetId;
                var row = Row(38);
                int rightW = P(150);
                int textW = row.Width - rightW - P(10);

                Lbl(row, m.Title, F(9.5f, FontStyle.Bold), Theme.Text, 0, 0, textW);
                Lbl(row, m.Geometry + "   ·   #" + m.TargetId, F(8f), Theme.Muted, 0, P(19), textW);

                if (isMain)
                {
                    var badge = new Label
                    {
                        Text = "ОСНОВНОЙ",
                        Font = F(7.5f, FontStyle.Bold),
                        ForeColor = Theme.Green,
                        BackColor = Color.Transparent,
                        AutoSize = true
                    };
                    row.Controls.Add(badge);
                    badge.Location = new Point(row.Width - badge.PreferredSize.Width, P(4));
                }
                else
                {
                    var btn = new FlatButton
                    {
                        Text = "Сделать основным",
                        Font = F(8.5f, FontStyle.Bold),
                        Bounds = new Rectangle(row.Width - rightW, P(2), rightW, P(26))
                    };
                    var captured = m;
                    btn.Click += (s, e) =>
                    {
                        Program.SetMainMonitor(captured);
                        SetStatus("Основной: " + captured.Title);
                        ReloadAll();
                    };
                    row.Controls.Add(btn);
                }
            }
        }

        // ------------------------------------------------------------- 2. пресеты

        private void BuildPresetsBlock()
        {
            BeginBlock(0, 1, "Пресеты");
            PresetRow(1, Program.Config.Preset1, "Ctrl+Shift+Num1");
            PresetRow(2, Program.Config.Preset2, "Ctrl+Shift+Num2");
        }

        private void PresetRow(int number, Preset preset, string hotkey)
        {
            var row = Row(38);
            int rightW = P(230);
            int textW = row.Width - rightW - P(10);

            string title = number + ". " + (preset != null ? preset.Name : "");
            string sub = hotkey + "   ·   " + ((preset != null && !preset.IsEmpty)
                ? preset.Paths.Count + " монит."
                : "встроенный режим");

            Lbl(row, title, F(9.5f, FontStyle.Bold), Theme.Text, 0, 0, textW);
            Lbl(row, sub, F(8f), Theme.Muted, 0, P(19), textW);

            var apply = new FlatButton
            {
                Text = "Применить",
                Accent = true,
                Font = F(8.5f, FontStyle.Bold),
                Bounds = new Rectangle(row.Width - rightW, P(2), P(110), P(26))
            };
            apply.Click += (s, e) =>
            {
                Program.ApplyPreset(number);
                SetStatus("Пресет " + number + " применён");
                ReloadAll();
            };
            row.Controls.Add(apply);

            var save = new FlatButton
            {
                Text = "Перезаписать",
                Font = F(8.5f, FontStyle.Bold),
                Bounds = new Rectangle(row.Width - P(112), P(2), P(112), P(26))
            };
            save.Click += (s, e) =>
            {
                Program.SavePreset(number);
                SetStatus("Пресет " + number + " сохранён");
                ReloadAll();
            };
            row.Controls.Add(save);
        }

        // ------------------------------------------------------------- 3. картинки

        private void BuildImagesBlock(List<MonitorInfo> monitors, MonitorInfo primary)
        {
            BeginBlock(0, 2, "Картинки на вторичных мониторах");

            var secondary = monitors.Where(m => primary == null || m.TargetId != primary.TargetId).ToList();

            if (secondary.Count == 0)
            {
                Lbl(_cur, "Вторичных мониторов сейчас нет", F(8.5f), Theme.Muted, P(Pad), _y, InnerW);
                _y += P(24);
            }
            else
            {
                foreach (var m in secondary)
                {
                    string path;
                    Program.Config.OverlayImages.TryGetValue(m.Key, out path);

                    var row = Row(38);
                    int rightW = P(150);
                    int textW = row.Width - rightW - P(10);

                    Lbl(row, m.Title, F(9.5f, FontStyle.Bold), Theme.Text, 0, 0, textW);
                    Lbl(row,
                        string.IsNullOrEmpty(path) ? "картинка не выбрана" : Path.GetFileName(path),
                        F(8f),
                        string.IsNullOrEmpty(path) ? Theme.Muted : Theme.Green,
                        0, P(19), textW);

                    var pick = new FlatButton
                    {
                        Text = "Выбрать…",
                        Font = F(8.5f, FontStyle.Bold),
                        Bounds = new Rectangle(row.Width - rightW, P(2), P(110), P(26))
                    };
                    var captured = m;
                    pick.Click += (s, e) =>
                    {
                        using (var dlg = new OpenFileDialog
                        {
                            Title = "Картинка для " + captured.Title,
                            Filter = "Изображения|*.jpg;*.jpeg;*.png;*.bmp;*.gif|Все файлы|*.*"
                        })
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                            {
                                Program.Config.OverlayImages[captured.Key] = dlg.FileName;
                                Program.Config.Save();
                                Program.Overlays.Preload(Program.Config.OverlayImages);
                                Program.SyncLockStubs();
                                SetStatus("Картинка: " + Path.GetFileName(dlg.FileName));
                                ReloadAll();
                            }
                        }
                    };
                    row.Controls.Add(pick);

                    var clear = new FlatButton
                    {
                        Text = "✕",
                        Danger = true,
                        Font = F(8.5f, FontStyle.Bold),
                        Bounds = new Rectangle(row.Width - P(34), P(2), P(34), P(26))
                    };
                    clear.Click += (s, e) =>
                    {
                        Program.Config.OverlayImages.Remove(captured.Key);
                        Program.Config.Save();
                        Program.Overlays.Preload(Program.Config.OverlayImages);
                        Program.SyncLockStubs();
                        SetStatus("Картинка убрана");
                        ReloadAll();
                    };
                    row.Controls.Add(clear);
                }
            }

            var stubs = new FlatCheck
            {
                Text = "Те же картинки на экране блокировки",
                Checked = Program.Config.LockStubsEnabled,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            stubs.CheckedChanged += (s, e) =>
            {
                Program.Config.LockStubsEnabled = stubs.Checked;
                Program.Config.Save();
                Program.RefreshMenu();
                Program.SyncLockStubs();
                SetStatus(stubs.Checked ? "Локскрин: картинки включены" : "Локскрин: картинки выключены");
            };
            _cur.Controls.Add(stubs);
            _y += P(28);

            string info = LockStubs.Available
                ? (string.IsNullOrEmpty(LockStubs.LastStatus) ? "служба установлена, ещё не синхронизировалась" : LockStubs.LastStatus)
                : "служба VoidVolker LockScreen не установлена";
            Lbl(_cur, info, F(8f), Theme.Muted, P(Pad) + P(16), _y, InnerW - P(16));
        }

        // ------------------------------------------------------------- 4. хоткеи

        private void BuildHotkeysBlock()
        {
            BeginBlock(1, 0, "Горячие клавиши");

            var master = new FlatCheck
            {
                Text = "Хоткеи включены",
                Checked = Program.Config.HotkeysEnabled,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            master.CheckedChanged += (s, e) =>
            {
                Program.Config.HotkeysEnabled = master.Checked;
                Program.Config.Save();
                Program.ApplyHotkeys();
                Program.RefreshMenu();
                SetStatus(master.Checked ? "Хоткеи включены" : "Хоткеи выключены");
            };
            _cur.Controls.Add(master);
            _y += P(26);

            HotkeyRow("Только основной", "Ctrl+Shift+Num1", Program.Config.HotkeyPreset1,
                v => Program.Config.HotkeyPreset1 = v);
            HotkeyRow("Все мониторы", "Ctrl+Shift+Num2", Program.Config.HotkeyPreset2,
                v => Program.Config.HotkeyPreset2 = v);
            HotkeyRow("Запереть / отпустить мышь", "Ctrl+Shift+P", Program.Config.HotkeyCursor,
                v => Program.Config.HotkeyCursor = v);
            HotkeyRow("Перезапуск Explorer", "Ctrl+Shift+Num3", Program.Config.HotkeyExplorer,
                v => Program.Config.HotkeyExplorer = v);
            HotkeyRow("Погасить мониторы", "Ctrl+Shift+Num4", Program.Config.HotkeyMonitorOff,
                v => Program.Config.HotkeyMonitorOff = v);
            HotkeyRow("Вернуть иконки на место", "Ctrl+Shift+Num5", Program.Config.HotkeyIconsRestore,
                v => Program.Config.HotkeyIconsRestore = v);
        }

        private void HotkeyRow(string name, string keys, bool value, Action<bool> setter)
        {
            var row = Row(22);

            var chk = new FlatCheck
            {
                Text = "",
                Checked = value,
                Bounds = new Rectangle(0, P(1), P(26), P(20))
            };
            chk.CheckedChanged += (s, e) =>
            {
                setter(chk.Checked);
                Program.Config.Save();
                Program.ApplyHotkeys();
                Program.RefreshMenu();
            };
            row.Controls.Add(chk);

            Lbl(row, name, F(9f), Theme.Text, P(28), P(1), P(300));

            var k = new Label
            {
                Text = keys,
                Font = F(8f),
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = true
            };
            row.Controls.Add(k);
            k.Location = new Point(row.Width - k.PreferredSize.Width, P(3));
        }

        // ------------------------------------------------------------- 5. прочее

        private void BuildMiscBlock()
        {
            BeginBlock(1, 1, "Прочее");

            var info = new InfoButton
            {
                Font = F(8.5f, FontStyle.Bold),
                Size = new Size(P(20), P(20)),
                Location = new Point(P(BlockW) - P(Pad) - P(20), P(Pad) - P(1))
            };
            info.Click += (s, e) =>
            {
                using (var guide = new GuideForm()) guide.ShowDialog(this);
            };
            _cur.Controls.Add(info);

            bool auto = false;
            try { auto = Autostart.IsEnabled(); } catch { }

            var row = Row(24);
            Lbl(row, "Автозапуск при входе в систему", F(9f), Theme.Text, 0, P(3), P(300));
            var val = new Label
            {
                Text = auto ? "включён" : "выключен",
                Font = F(8f, FontStyle.Bold),
                ForeColor = auto ? Theme.Green : Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = true
            };
            row.Controls.Add(val);
            val.Location = new Point(row.Width - val.PreferredSize.Width, P(4));

            var enforce = new FlatCheck
            {
                Text = "Держать основной монитор в (0,0) при смене топологии",
                Checked = Program.Config.EnforcePrimary,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            enforce.CheckedChanged += (s, e) =>
            {
                Program.Config.EnforcePrimary = enforce.Checked;
                Program.Config.Save();
            };
            _cur.Controls.Add(enforce);
            _y += P(30);

            var balloon = new FlatCheck
            {
                Text = "Показывать всплывающие уведомления",
                Checked = Program.Config.ShowBalloonOnAction,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            balloon.CheckedChanged += (s, e) =>
            {
                Program.Config.ShowBalloonOnAction = balloon.Checked;
                Program.Config.Save();
            };
            _cur.Controls.Add(balloon);

            _y += P(30);

            // --- иконки рабочего стола: заголовок слева, две кнопки справа
            var iconsCap = new Label
            {
                Text = "ИКОНКИ РАБОЧЕГО СТОЛА",
                Font = F(8f, FontStyle.Bold),
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(P(Pad), _y + P(7))
            };
            _cur.Controls.Add(iconsCap);

            var iconsSave = new FlatButton
            {
                Text = "Запомнить",
                Font = F(8.5f, FontStyle.Bold),
                Bounds = new Rectangle(_cur.Width - P(Pad) - P(226), _y, P(110), P(26))
            };
            iconsSave.Click += (s, e) =>
            {
                Program.SaveIconLayoutNow();
                ReloadAll();
            };
            _cur.Controls.Add(iconsSave);

            var iconsBack = new FlatButton
            {
                Text = "Вернуть",
                Accent = true,
                Font = F(8.5f, FontStyle.Bold),
                Bounds = new Rectangle(_cur.Width - P(Pad) - P(110), _y, P(110), P(26))
            };
            iconsBack.Click += (s, e) =>
            {
                Program.RestoreIcons("из настроек", true);
                ReloadAll();
            };
            _cur.Controls.Add(iconsBack);

            _y += P(32);

            var iconsRestore = new FlatCheck
            {
                Text = "Разрешить работу с иконками (Запомнить / Вернуть)",
                Checked = Program.Config.DesktopIconsEnabled,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            iconsRestore.CheckedChanged += (s, e) =>
            {
                Program.Config.DesktopIconsEnabled = iconsRestore.Checked;
                Program.Config.Save();
                SetStatus(iconsRestore.Checked ? "Работа с иконками включена" : "Работа с иконками выключена");
            };
            _cur.Controls.Add(iconsRestore);
            _y += P(30);

            var iconsPrimary = new FlatCheck
            {
                Text = "Держать иконки только на основном мониторе",
                Checked = Program.Config.IconsKeepOnPrimary,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            iconsPrimary.CheckedChanged += (s, e) =>
            {
                Program.Config.IconsKeepOnPrimary = iconsPrimary.Checked;
                Program.Config.Save();
                SetStatus(iconsPrimary.Checked ? "Иконки только на основном" : "Иконки могут быть на любом мониторе");
            };
            _cur.Controls.Add(iconsPrimary);
            _y += P(30);

            var iconsAuto = new FlatCheck
            {
                Text = "Запоминать раскладку автоматически, когда двигаю иконки",
                Checked = Program.Config.IconsAutoSave,
                Bounds = new Rectangle(P(Pad), _y, InnerW, P(24))
            };
            iconsAuto.CheckedChanged += (s, e) =>
            {
                Program.Config.IconsAutoSave = iconsAuto.Checked;
                Program.Config.Save();
                SetStatus(iconsAuto.Checked ? "Автозапоминание раскладки включено" : "Автозапоминание раскладки выключено");
                if (iconsAuto.Checked) Program.StartIconWatcher();
            };
            _cur.Controls.Add(iconsAuto);
        }

        // ------------------------------------------------------------- 6. статус

        private void BuildStatusBlock(List<MonitorInfo> monitors, MonitorInfo primary)
        {
            BeginBlock(1, 2, "Статус");

            StatusLine("Экранов", monitors.Count.ToString());
            StatusLine("Основной", primary != null ? primary.Title : "—");
            StatusLine("Раскладка", monitors.Count > 1 ? "расширенный (EXTEND)" : "один экран");

            var icons = DesktopIcons.Load();
            StatusLine("Иконки", icons == null || icons.IsEmpty
                ? "раскладка не сохранена"
                : icons.Items.Count + " шт. · " + icons.SavedAt);

            StatusLine("Хоткеи", Program.Config.HotkeysEnabled ? "включены" : "выключены");
            StatusLine("Лог", Log.FilePath);
        }

        private void StatusLine(string caption, string value)
        {
            var row = Row(22);
            Lbl(row, caption, F(8.5f), Theme.Muted, 0, P(2), P(110));

            var v = new Label
            {
                Text = value ?? "",
                Font = F(8.5f),
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                AutoSize = false,
                AutoEllipsis = true,
                Bounds = new Rectangle(P(120), P(2), Math.Max(P(60), row.Width - P(120)), P(18))
            };
            row.Controls.Add(v);
        }
    }
}

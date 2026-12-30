using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace DisplayManager
{
    /// <summary>
    /// Короткий гайд: что делает каждая клавиша. Открывается кнопкой «i» в блоке «Прочее».
    ///
    /// DPI: как и в основном окне, весь макет задан в логических пикселях (96 dpi)
    /// и умножается на _s. При переносе на другой монитор приходит OnDpiChanged,
    /// окно пересобирается и остаётся на месте — вёрстка не ломается.
    /// </summary>
    internal sealed class GuideForm : Form
    {
        private const int DesignW = 780;
        private const int DesignH = 690;
        private const int Pad = 26;
        private const int HeaderH = 64;
        private const int FooterH = 62;

        private float _s = 1f;
        private float _dpi = 1f;   // DeviceDpi / 96 — на столько Windows сама растягивает шрифты

        private readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();

        private Panel _body;
        private int _y;

        // перетаскивание: держим точку старта в ЭКРАННЫХ координатах,
        // чтобы смена масштаба при переходе между мониторами не сбивала окно
        private bool _dragging;
        private Point _dragStartScreen;
        private Point _dragOrigin;

        public GuideForm()
        {
            Text = "Гайд";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            Padding = new Padding(2);   // место под обводку 2px, как в основном окне
            ShowInTaskbar = false;

            SetStyle(ControlStyles.ResizeRedraw, true);

            _s = ComputeScale();
            BuildAll();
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
            int scroll = ScrollPos();
            BuildAll();

            // окно сменило размер — продолжаем тащить от новой позиции,
            // иначе следующий MouseMove дёрнет его назад
            _dragOrigin = Location;
            _dragStartScreen = Cursor.Position;

            RestoreScroll(scroll);
            ClampToScreen(keep);
        }

        private int ScrollPos()
        {
            try { return _body != null ? _body.VerticalScroll.Value : 0; }
            catch { return 0; }
        }

        private void RestoreScroll(int value)
        {
            if (_body == null || value <= 0) return;
            try
            {
                int max = _body.VerticalScroll.Maximum - _body.VerticalScroll.LargeChange + 1;
                _body.VerticalScroll.Value = Math.Max(0, Math.Min(value, Math.Max(0, max)));
                _body.PerformLayout();
            }
            catch { }
        }

        private void ClampToScreen(Point preferred)
        {
            Screen scr = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            Rectangle wa = scr.WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(preferred.X, wa.Right - Width));
            int y = Math.Max(wa.Top, Math.Min(preferred.Y, wa.Bottom - Height));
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
                f = new Font("Segoe UI", Math.Max(1f, pt * _s / _dpi), style, GraphicsUnit.Point);
                _fonts[key] = f;
            }
            return f;
        }

        private Font Mono(float pt)
        {
            string key = "mono" + pt.ToString("0.##");
            Font f;
            if (!_fonts.TryGetValue(key, out f))
            {
                f = new Font("Consolas", Math.Max(1f, pt * _s / _dpi), FontStyle.Regular, GraphicsUnit.Point);
                _fonts[key] = f;
            }
            return f;
        }

        private void DropFonts()
        {
            foreach (var f in _fonts.Values) { try { f.Dispose(); } catch { } }
            _fonts.Clear();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DropFonts();
            base.OnFormClosed(e);
        }

        // ------------------------------------------------------------- отрисовка

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // та же обводка 2px, что и у основного окна
            using (var p = new Pen(Theme.Outline, 2f))
                e.Graphics.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            base.OnKeyDown(e);
        }

        // ------------------------------------------------------------- каркас

        private void BuildAll()
        {
            int scroll = ScrollPos();

            SuspendLayout();
            foreach (Control c in Controls.Cast<Control>().ToArray()) c.Dispose();
            Controls.Clear();
            DropFonts();

            int w = P(DesignW);
            int h = P(DesignH);

            var header = new Panel { Dock = DockStyle.Top, Height = P(HeaderH), BackColor = Theme.Bg };
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true };
            var footer = new Panel { Dock = DockStyle.Bottom, Height = P(FooterH), BackColor = Theme.Bg };

            Controls.Add(body);
            Controls.Add(footer);
            Controls.Add(header);

            var title = new Label
            {
                Text = "Гайд",
                Font = F(15f, FontStyle.Bold),
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(P(Pad), P(12))
            };
            header.Controls.Add(title);

            var close = new FlatButton
            {
                Text = "✕",
                Danger = true,
                Font = F(9f, FontStyle.Bold),
                Bounds = new Rectangle(w - P(Pad) - P(34), P(14), P(34), P(30))
            };
            close.Click += (s, e) => Close();
            header.Controls.Add(close);

            // перетаскивание за шапку (и за заголовок)
            MouseEventHandler down = (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                _dragging = true;
                _dragStartScreen = Cursor.Position;
                _dragOrigin = Location;
            };
            MouseEventHandler move = (s, e) =>
            {
                if (!_dragging) return;
                Point now = Cursor.Position;
                Location = new Point(_dragOrigin.X + now.X - _dragStartScreen.X,
                                     _dragOrigin.Y + now.Y - _dragStartScreen.Y);
            };
            MouseEventHandler up = (s, e) =>
            {
                if (!_dragging) return;
                _dragging = false;
                ClampToScreen(Location);
            };
            header.MouseDown += down; header.MouseMove += move; header.MouseUp += up;
            title.MouseDown += down; title.MouseMove += move; title.MouseUp += up;
            header.DoubleClick += (s, e) => ClampToScreen(Location);

            var ok = new FlatButton
            {
                Text = "Понятно",
                Accent = true,
                Font = F(9f, FontStyle.Bold),
                Bounds = new Rectangle(w - P(Pad) - P(130), P(14), P(130), P(32))
            };
            ok.Click += (s, e) => Close();
            footer.Controls.Add(ok);

            _body = body;
            _y = 0;

            Section("Что это");
            Para("DisplayManager живёт в трее и держит раскладку мониторов под контролем: " +
                 "основной монитор всегда в (0,0), остальные — рядом. Всё управление хоткеями, " +
                 "окно настроек открывается из трея.");

            Section("Горячие клавиши");
            Item("Ctrl+Shift+1", "Оставить только основной монитор — вторичные отключаются.");
            Item("Ctrl+Shift+2", "Вернуть расширенный режим — все мониторы включены.");
            Item("Ctrl+Shift+P", "Запереть курсор в основном мониторе. Ещё раз — отпустить.");
            Item("Ctrl+Shift+3", "Перезапустить Explorer, если пропала панель задач.");
            Item("Ctrl+Shift+4", "Погасить мониторы через 3 с. Сначала плашка, через 3 с экран гаснет. Разбудит любая клавиша.");

            Section("Пресеты");
            Para("«Перезаписать» запоминает текущую раскладку под номером пресета. " +
                 "«Применить» возвращает её одной кнопкой, а хоткеи Ctrl+Shift+1 и Ctrl+Shift+2 " +
                 "применяют пресет 1 и 2 — и встроенный режим, и сохранённую раскладку.");

            Section("Картинки и экран блокировки");
            Para("В блоке «Картинки» выбери файл для вторичного монитора — он показывается вместо " +
                 "рабочего стола, пока монитор не используется. Галочка ниже дублирует те же картинки " +
                 "на экран блокировки (через службу VoidVolker LockScreen).");

            Section("Если что-то пошло не так");
            Para("Раскладка сломалась или основной монитор пропал — запусти DisplayManager.exe --restore. " +
                 "Лог лежит рядом с программой: DisplayManager.log.");

            ClientSize = new Size(w, h);

            ResumeLayout(true);
            RestoreScroll(scroll);
        }

        private int BodyW => P(DesignW) - P(Pad) * 2 - P(16);

        private void Section(string caption)
        {
            _y += _y == 0 ? 0 : P(14);
            var l = new Label
            {
                Text = caption.ToUpperInvariant(),
                Font = F(8f, FontStyle.Bold),
                ForeColor = Theme.Muted,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(P(Pad), _y)
            };
            _body.Controls.Add(l);
            _y += l.PreferredSize.Height + P(8);
        }

        private void Para(string text)
        {
            var l = new Label
            {
                Text = text,
                Font = F(9.5f),
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                AutoSize = true,
                MaximumSize = new Size(BodyW, 0),
                Location = new Point(P(Pad), _y)
            };
            _body.Controls.Add(l);
            _y += l.PreferredSize.Height + P(10);
        }

        private void Item(string keys, string text)
        {
            int keyW = P(110);
            var k = new Label
            {
                Text = keys,
                Font = Mono(8.5f),
                ForeColor = Theme.Accent,
                BackColor = Color.Transparent,
                AutoSize = false,
                Bounds = new Rectangle(P(Pad), _y + P(1), keyW, P(18))
            };
            _body.Controls.Add(k);

            var t = new Label
            {
                Text = text,
                Font = F(9.5f),
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                AutoSize = true,
                MaximumSize = new Size(BodyW - keyW, 0),
                Location = new Point(P(Pad) + keyW, _y)
            };
            _body.Controls.Add(t);
            _y += Math.Max(t.PreferredSize.Height, P(18)) + P(8);
        }
    }
}

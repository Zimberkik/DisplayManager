using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DisplayManager.Native;

namespace DisplayManager
{
    /// <summary>Окно-заглушка с картинкой на одном вторичном мониторе.</summary>
    internal sealed class CoverForm : Form
    {
        private readonly Rectangle _primary;
        private readonly Rectangle _target;
        private readonly Action _onEscape;
        private Image _image;

        public CoverForm(Rectangle monitorBounds, Rectangle primaryBounds, Image image, Action onEscape)
        {
            _primary = primaryBounds;
            _target = monitorBounds;
            _onEscape = onEscape;
            _image = image;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            DoubleBuffered = true;
            KeyPreview = true;
            TopMost = true;            // иначе окна на этом мониторе закроют заглушку
            ControlBox = false;
            Text = "DisplayManager cover";

            Bounds = monitorBounds;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW — не показывать в Alt+Tab
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (_image != null)
            {
                // "cover": заполняем монитор целиком, лишнее обрезаем
                float sx = ClientSize.Width / (float)_image.Width;
                float sy = ClientSize.Height / (float)_image.Height;
                float s = Math.Max(sx, sy);
                int w = (int)Math.Ceiling(_image.Width * s);
                int h = (int)Math.Ceiling(_image.Height * s);
                int x = (ClientSize.Width - w) / 2;
                int y = (ClientSize.Height - h) / 2;
                g.DrawImage(_image, new Rectangle(x, y, w, h));
            }
            else
            {
                g.Clear(Color.Black);
            }
        }

        protected override void WndProc(ref Message m)
        {
            // Держим окно ровно на своём мониторе: не даём Windows утащить его на основной.
            // ВАЖНО: раньше здесь стоял Hide() — и заглушка пряталась сама ещё до первого кадра.
            if (m.Msg == Win32.WM_WINDOWPOSCHANGING)
            {
                var pos = (Win32.WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(Win32.WINDOWPOS));
                if ((pos.flags & (uint)Win32.SWP_NOMOVE) == 0)
                {
                    pos.x = _target.X;
                    pos.y = _target.Y;
                    pos.cx = _target.Width;
                    pos.cy = _target.Height;
                    Marshal.StructureToPtr(pos, m.LParam, false);
                }
            }

            if (m.Msg == Win32.WM_KEYDOWN && m.WParam.ToInt32() == Win32.VK_ESCAPE)
            {
                if (_onEscape != null) _onEscape();
                return;
            }

            if (m.Msg == Win32.WM_LBUTTONDBLCLK)
            {
                if (_onEscape != null) _onEscape();
                return;
            }

            base.WndProc(ref m);
        }

        private void HideSafe()
        {
            try { Hide(); } catch { }
        }

        public void SwapImage(Image img)
        {
            _image = img;
            Invalidate();
        }
    }

    /// <summary>Модуль 2: картинки на вторичных мониторах при блокировке сессии.</summary>
    internal sealed class LockOverlayManager : IDisposable
    {
        private readonly List<CoverForm> _forms = new List<CoverForm>();
        private readonly Dictionary<string, Bitmap> _cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        private readonly Control _invoker;
        private bool _visible;

        public LockOverlayManager(Control invoker)
        {
            _invoker = invoker;
        }

        public bool IsVisible { get { return _visible; } }

        /// <summary>Заранее декодируем все картинки в память, чтобы при блокировке не читать с диска.</summary>
        public void Preload(Dictionary<string, string> map)
        {
            var fresh = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in map)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(kv.Value) || !System.IO.File.Exists(kv.Value)) continue;
                    using (var tmp = Image.FromFile(kv.Value))
                    {
                        var bmp = new Bitmap(tmp.Width, tmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (var g = Graphics.FromImage(bmp)) g.DrawImage(tmp, 0, 0, tmp.Width, tmp.Height);
                        fresh[kv.Key] = bmp;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Не удалось загрузить картинку '" + kv.Value + "': " + ex.Message);
                }
            }

            foreach (var b in _cache.Values) b.Dispose();
            _cache.Clear();
            foreach (var kv in fresh) _cache[kv.Key] = kv.Value;

            Log.Info("Предзагружено картинок: " + _cache.Count);
        }

        public void Show(List<MonitorInfo> monitors, MonitorInfo primary)
        {
            if (_visible) return;
            if (monitors == null || primary == null) return;

            var primaryRect = new Rectangle(primary.X, primary.Y, primary.Width, primary.Height);
            HideAllInternal();

            foreach (var m in monitors)
            {
                if (m.IsPrimary) continue;                       // защита 1: никогда на основном
                if (m.X == primary.X && m.Y == primary.Y) continue;

                Bitmap img;
                if (!_cache.TryGetValue(m.Key, out img)) continue;

                var rect = new Rectangle(m.X, m.Y, m.Width, m.Height);
                if (rect.IntersectsWith(primaryRect)) continue;  // защита 1: не пересекаемся с основным

                try
                {
                    var f = new CoverForm(rect, primaryRect, img, Hide);
                    _forms.Add(f);
                    f.Show();
                    f.Bounds = rect;          // позицию ставим ПОСЛЕ Show: при создании хэндла WinForms её сбрасывает
                    f.TopMost = true;
                    Log.Info("Заглушка " + m.Key + " -> " + rect.X + "," + rect.Y + " " + rect.Width + "x" + rect.Height);
                }
                catch (Exception ex)
                {
                    Log.Error("Не удалось показать заглушку на " + m.Title, ex);
                }
            }

            _visible = true;
            Log.Info("Заглушки показаны (" + _forms.Count + ")");
        }

        public void Hide()
        {
            if (!_visible) return;
            HideAllInternal();
            _visible = false;
            Log.Info("Заглушки скрыты");
        }

        private void HideAllInternal()
        {
            foreach (var f in _forms.ToArray())
            {
                try { f.Hide(); f.Close(); f.Dispose(); } catch { }
            }
            _forms.Clear();
        }

        public void Dispose()
        {
            HideAllInternal();
            foreach (var b in _cache.Values) b.Dispose();
            _cache.Clear();
        }
    }
}

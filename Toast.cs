using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DisplayManager
{
    /// <summary>Маленькая плашка-уведомление в правом нижнем углу. Живёт 1 секунду и растворяется.</summary>
    internal static class Toast
    {
        private static ToastForm _current;

        public static void Show(string text, Color accent)
        {
            try
            {
                if (_current != null && !_current.IsDisposed) _current.ForceClose();
                _current = new ToastForm(text, accent);
                _current.ShowToast();
            }
            catch (Exception ex)
            {
                Log.Error("Toast", ex);
            }
        }
    }

    internal sealed class ToastForm : Form
    {
        private readonly string _text;
        private readonly Color _accent;
        private readonly System.Windows.Forms.Timer _hold;
        private readonly System.Windows.Forms.Timer _fade;
        private bool _closing;

        public ToastForm(string text, Color accent)
        {
            _text = text;
            _accent = accent;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(28, 32, 39);
            DoubleBuffered = true;

            var measured = TextRenderer.MeasureText(text, Theme.FBody);
            ClientSize = new Size(Math.Max(170, measured.Width + 44), 44);

            var scr = Screen.FromPoint(Cursor.Position);
            var wa = scr.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);

            _hold = new System.Windows.Forms.Timer { Interval = 1000 };
            _hold.Tick += (s, e) => { _hold.Stop(); _fade.Start(); };

            _fade = new System.Windows.Forms.Timer { Interval = 40 };
            _fade.Tick += (s, e) =>
            {
                Opacity -= 0.14;
                if (Opacity <= 0.03) ForceClose();
            };
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public void ShowToast()
        {
            Opacity = 0.97;
            Show();
            _hold.Start();
        }

        public void ForceClose()
        {
            if (_closing) return;
            _closing = true;
            try { _hold.Stop(); _fade.Stop(); } catch { }
            try { Close(); } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Round(r, 10))
            {
                using (var b = new SolidBrush(Color.FromArgb(28, 32, 39)))
                    g.FillPath(b, path);

                // акцентная полоска слева, обрезанная по скруглению
                var old = g.Clip;
                g.SetClip(path);
                using (var b = new SolidBrush(_accent))
                    g.FillRectangle(b, 0, 0, 4, Height);
                g.Clip = old;
            }

            TextRenderer.DrawText(g, _text, Theme.FBody,
                new Rectangle(17, 0, Width - 25, Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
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
}

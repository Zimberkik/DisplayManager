using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DisplayManager
{
    /// <summary>Палитра и шрифты в стиле остальных проектов ZimSoft (PhoneLink).</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(15, 17, 21);
        public static readonly Color Card = Color.FromArgb(23, 26, 32);
        public static readonly Color CardHover = Color.FromArgb(29, 33, 41);
        public static readonly Color Border = Color.FromArgb(38, 43, 51);
        public static readonly Color Text = Color.FromArgb(232, 234, 237);
        public static readonly Color Muted = Color.FromArgb(138, 145, 156);
        public static readonly Color Accent = Color.FromArgb(76, 141, 255);
        public static readonly Color AccentHover = Color.FromArgb(110, 165, 255);
        public static readonly Color AccentDown = Color.FromArgb(52, 120, 235);
        public static readonly Color Green = Color.FromArgb(61, 220, 132);
        public static readonly Color Orange = Color.FromArgb(255, 181, 71);
        public static readonly Color Red = Color.FromArgb(255, 92, 92);
        public static readonly Color Purple = Color.FromArgb(176, 156, 255);
        public static readonly Color Teal = Color.FromArgb(94, 208, 214);
        public static readonly Color Btn = Color.FromArgb(35, 40, 48);
        public static readonly Color BtnHover = Color.FromArgb(43, 49, 59);
        public static readonly Color BtnDown = Color.FromArgb(30, 34, 41);
        public static readonly Color Outline = Color.FromArgb(43, 49, 59);

        public static readonly Font FTitle = new Font("Segoe UI", 10f, FontStyle.Bold);
        public static readonly Font FSub = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        public static readonly Font FSmall = new Font("Segoe UI", 8f, FontStyle.Bold);
        public static readonly Font FBtn = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        public static readonly Font FHead = new Font("Segoe UI", 12f, FontStyle.Bold);
        public static readonly Font FBig = new Font("Segoe UI", 15f, FontStyle.Bold);
        public static readonly Font FBody = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font FMono = new Font("Consolas", 9f, FontStyle.Regular);
    }

    /// <summary>Плоская кнопка с закруглением — как в остальных проектах.</summary>
    internal sealed class FlatButton : Control
    {
        public bool Accent { get; set; }
        public bool Danger { get; set; }
        private bool _hover, _down;

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Theme.FBtn;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            Height = 32;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill, border, fg;
            if (!Enabled) { fill = Color.FromArgb(26, 30, 36); border = Color.FromArgb(32, 37, 44); fg = Color.FromArgb(90, 97, 106); }
            else if (Accent)
            {
                fill = _down ? Theme.AccentDown : (_hover ? Theme.AccentHover : Theme.Accent);
                border = fill; fg = Color.White;
            }
            else if (Danger)
            {
                fill = _down ? Color.FromArgb(180, 55, 55) : (_hover ? Color.FromArgb(230, 80, 80) : Color.FromArgb(60, 34, 38));
                border = Color.FromArgb(120, 55, 60); fg = _hover || _down ? Color.White : Theme.Red;
            }
            else
            {
                fill = _down ? Theme.BtnDown : (_hover ? Theme.BtnHover : Theme.Btn);
                border = Theme.Border; fg = Theme.Text;
            }

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Round(r, 8))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            TextRenderer.DrawText(g, Text, Font, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        internal static GraphicsPath Round(Rectangle r, int radius)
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

    /// <summary>Тёмный чекбокс с акцентной галочкой.</summary>
    internal sealed class FlatCheck : Control
    {
        private bool _checked;
        public bool Checked
        {
            get { return _checked; }
            set { _checked = value; Invalidate(); OnCheckedChanged(EventArgs.Empty); }
        }
        public event EventHandler CheckedChanged;
        private void OnCheckedChanged(EventArgs e) { var h = CheckedChanged; if (h != null) h(this, e); }

        private bool _hover;

        public FlatCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Theme.FBody;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            Height = 24;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            // переключается ТОЛЬКО сам квадратик, клик по тексту/строке — нет
            var box = new Rectangle(1, (Height - 18) / 2, 18, 18);
            var hit = new Rectangle(box.X - 3, box.Y - 3, box.Width + 6, box.Height + 6);
            if (hit.Contains(e.Location)) Checked = !Checked;
            base.OnMouseDown(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(1, (Height - 18) / 2, 18, 18);

            using (var path = FlatButton.Round(box, 5))
            using (var b = new SolidBrush(_checked ? Theme.Accent : (_hover ? Theme.BtnHover : Theme.Btn)))
            using (var p = new Pen(_checked ? Theme.Accent : Theme.Border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            if (_checked)
            {
                using (var pen = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(box.X + 4.5f, box.Y + 9f),
                        new PointF(box.X + 8f, box.Y + 12.5f),
                        new PointF(box.X + 13.5f, box.Y + 6f)
                    });
                }
            }

            var tr = new Rectangle(box.Right + 8, 0, Width - box.Right - 10, Height);
            TextRenderer.DrawText(g, Text, Font, tr, Enabled ? Theme.Text : Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);        }
    }

    /// <summary>Карточка-панель с заголовком.</summary>
    internal sealed class CardPanel : Panel
    {
        public string Caption { get; set; }

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = FlatButton.Round(r, 10))
            using (var b = new SolidBrush(Theme.Card))
            using (var p = new Pen(Theme.Border))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            if (!string.IsNullOrEmpty(Caption))
            {
                using (var b = new SolidBrush(Theme.Muted))
                {
                    var title = Caption.ToUpperInvariant();
                    TextRenderer.DrawText(g, title, Theme.FSmall, new Rectangle(14, 10, Width - 28, 16), Theme.Muted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
}

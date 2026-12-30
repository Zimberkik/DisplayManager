using System;
using System.Drawing;
using System.Windows.Forms;
using DisplayManager.Native;

namespace DisplayManager
{
    /// <summary>Модуль 3: залипание курсора внутри основного монитора.</summary>
    internal sealed class CursorLock : IDisposable
    {
        private readonly System.Windows.Forms.Timer _timer;
        private Rectangle _bounds;
        private bool _active;

        public event Action<bool> StateChanged;

        public bool Active { get { return _active; } }

        public CursorLock()
        {
            _timer = new System.Windows.Forms.Timer { Interval = 250 };
            _timer.Tick += (s, e) => KeepAlive();
        }

        public void Enable(Rectangle primaryBounds)
        {
            _bounds = primaryBounds;
            _active = true;

            var r = new Win32.RECT
            {
                Left = _bounds.Left,
                Top = _bounds.Top,
                Right = _bounds.Right,
                Bottom = _bounds.Bottom
            };
            Win32.ClipCursor(ref r);
            _timer.Start();

            Log.Info("Курсор заперт в " + _bounds);
            Raise(true);
        }

        public void Disable()
        {
            if (!_active) return;
            _active = false;
            _timer.Stop();
            Win32.ClipCursor(IntPtr.Zero);
            Log.Info("Курсор освобождён");
            Raise(false);
        }

        public void Toggle(Rectangle primaryBounds)
        {
            if (_active) Disable();
            else Enable(primaryBounds);
        }

        /// <summary>Возвращает курсор внутрь основного монитора, если он уехал.</summary>
        private void KeepAlive()
        {
            if (!_active) return;

            Win32.RECT cur;
            if (!Win32.GetCursorPos(out Win32.POINT pt)) return;

            if (!Win32.PointInRect(pt.X, pt.Y, new Win32.RECT
            {
                Left = _bounds.Left, Top = _bounds.Top, Right = _bounds.Right, Bottom = _bounds.Bottom
            }))
            {
                int cx = _bounds.Left + _bounds.Width / 2;
                int cy = _bounds.Top + _bounds.Height / 2;
                Win32.SetCursorPos(cx, cy);
            }

            // если Windows сбросил клип (Alt+Tab и т.п.) — ставим заново
            if (Win32.GetClipCursor(out cur))
            {
                bool empty = cur.Right <= cur.Left || cur.Bottom <= cur.Top;
                if (empty) Win32.ClipCursor(IntPtr.Zero);
                else
                {
                    var r = new Win32.RECT
                    {
                        Left = _bounds.Left, Top = _bounds.Top,
                        Right = _bounds.Right, Bottom = _bounds.Bottom
                    };
                    Win32.ClipCursor(ref r);
                }
            }
            else
            {
                var r = new Win32.RECT
                {
                    Left = _bounds.Left, Top = _bounds.Top,
                    Right = _bounds.Right, Bottom = _bounds.Bottom
                };
                Win32.ClipCursor(ref r);
            }
        }

        private void Raise(bool state)
        {
            var h = StateChanged;
            if (h != null)
            {
                try { h(state); } catch (Exception ex) { Log.Error("Ошибка в StateChanged (курсор)", ex); }
            }
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
            if (_active) Win32.ClipCursor(IntPtr.Zero);
            _active = false;
        }
    }
}

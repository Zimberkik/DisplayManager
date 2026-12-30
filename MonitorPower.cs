using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace DisplayManager
{
    /// <summary>
    /// Гашение мониторов по клавише.
    ///
    /// Экран усыпляем штатной командой SC_MONITORPOWER (как это делает Windows при простое).
    /// Проснуться он может от любой активности, а нам нужно «только от клавиши»: поэтому,
    /// пока спим, ставим низкоуровневые хуки мыши и клавиатуры.
    ///   • мышь — глушим и тут же гасим экран снова (Windows не даёт запретить побудку от мыши);
    ///   • любая клавиша — снимаем хуки и просыпаемся. Сама клавиша съедается, чтобы
    ///     случайно ничего не нажать.
    /// Хуки к тому же снимаются сами, если процесс умрёт, — застрять без мыши и клавиатуры нельзя.
    /// </summary>
    internal sealed class MonitorPower : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MONITORPOWER = 0xF170;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        private HookProc _kbProc;
        private HookProc _msProc;
        private IntPtr _kbHook = IntPtr.Zero;
        private IntPtr _msHook = IntPtr.Zero;

        private DateTime _armedAt = DateTime.MinValue;
        private DateTime _lastOff = DateTime.MinValue;

        /// <summary>В момент гашения был активен виртуальный монитор (spacedesk).</summary>
        private bool _hasVirtual;

        /// <summary>Страховка: через полчаса «спящего» режима хуки снимаются сами.</summary>
        private const int LimitSeconds = 30 * 60;

        public bool Active { get { return _kbHook != IntPtr.Zero || _msHook != IntPtr.Zero; } }

        /// <summary>Проснулись по клавише — можно заново проверить раскладку.</summary>
        public event Action Woke;

        private int _fights;

        /// <summary>
        /// Экран реально включился, пока мы спим.
        ///
        /// С виртуальным монитором (spacedesk) воевать нельзя: он сам включает дисплей,
        /// а наше повторное гашение запускает петлю «выключил/включил» — экран мигает
        /// несколько раз в секунду, а сервер spacedesk перезапускается. Поэтому если
        /// при гашении был виртуальный монитор — после первого же самопроизвольного
        /// включения сдаёмся и снимаем хуки. Без виртуальных — не больше 3 попыток.
        /// </summary>
        internal void OnDisplayState(int state)
        {
            if (!Active) return;
            if (state != 1) return;

            if (_hasVirtual)
            {
                Log.Info("Экран включил виртуальный монитор (spacedesk) — не воюю, снимаю хуки");
                Disarm();
                return;
            }

            _fights++;
            if (_fights > 3)
            {
                Log.Warn("Экран упорно включается сам — снимаю хуки, больше не воюю");
                Disarm();
                return;
            }

            Log.Info("Экран включился сам — гашу снова (" + _fights + ")");
            TurnOffRawAsync();
        }

        /// <summary>Погасить все мониторы и ждать нажатия клавиши.</summary>
        public void TurnOff()
        {
            try
            {
                _fights = 0;
                _hasVirtual = DetectVirtual();
                Arm();
                TurnOffRawAsync();
            }
            catch (Exception ex) { Log.Error("MonitorPower.TurnOff", ex); }
        }

        /// <summary>Есть ли среди активных мониторов виртуальный (spacedesk и т.п.).</summary>
        private static bool DetectVirtual()
        {
            try
            {
                foreach (var m in DisplayService.GetActiveMonitors())
                    if (m.IsVirtual) return true;
            }
            catch (Exception ex)
            {
                Log.Warn("MonitorPower: не смог проверить виртуальные мониторы: " + ex.Message);
            }
            return false;
        }

        private void TurnOffRawAsync()
        {
            _lastOff = DateTime.Now;
            var t = new Thread(() =>
            {
                try
                {
                    IntPtr res;
                    SendMessageTimeout(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)2,
                        SMTO_ABORTIFHUNG, 1000, out res);
                }
                catch (Exception ex) { Log.Error("MonitorPower: SC_MONITORPOWER", ex); }
            }) { IsBackground = true };
            t.Start();
        }

        /// <summary>
        /// Явно включить мониторы (SC_MONITORPOWER -1).
        /// Клавишу, которой будим, мы съедаем — Windows её не видит и сам дисплеи
        /// не поднимает, поэтому физические панели просыпаются только от этой команды.
        /// </summary>
        private void TurnOnRaw()
        {
            var t = new Thread(() =>
            {
                try
                {
                    IntPtr res;
                    SendMessageTimeout(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)(-1),
                        SMTO_ABORTIFHUNG, 1000, out res);
                }
                catch (Exception ex) { Log.Error("MonitorPower: SC_MONITORPOWER on", ex); }
            }) { IsBackground = true };
            t.Start();
        }

        private void Arm()
        {
            _armedAt = DateTime.Now;
            if (Active) return;

            IntPtr mod = GetModuleHandle(null);
            _kbProc = KbHook;
            _msProc = MsHook;

            _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, mod, 0);
            if (_kbHook == IntPtr.Zero)
                Log.Warn("MonitorPower: хук клавиатуры не встал, код " + Marshal.GetLastWin32Error());

            _msHook = SetWindowsHookEx(WH_MOUSE_LL, _msProc, mod, 0);
            if (_msHook == IntPtr.Zero)
                Log.Warn("MonitorPower: хук мыши не встал, код " + Marshal.GetLastWin32Error());

            Log.Info("Мониторы погашены — разбудит нажатие клавиши");
        }

        private void Disarm()
        {
            try { if (_kbHook != IntPtr.Zero) UnhookWindowsHookEx(_kbHook); } catch { }
            try { if (_msHook != IntPtr.Zero) UnhookWindowsHookEx(_msHook); } catch { }
            _kbHook = IntPtr.Zero;
            _msHook = IntPtr.Zero;
        }

        private bool Expired()
        {
            return (DateTime.Now - _armedAt).TotalSeconds > LimitSeconds;
        }

        private IntPtr KbHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    if (_kbHook == IntPtr.Zero) return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

                    if (Expired())
                    {
                        Disarm();
                        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                    }

                    int w = wParam.ToInt32();
                    if (w == WM_KEYDOWN || w == WM_SYSKEYDOWN)
                    {
                        Disarm();
                        _fights = 0;
                        Log.Info("Мониторы: разбудили клавишей");
                        TurnOnRaw();     // физические панели поднимаем сами — клавишу мы съели
                        var h = Woke;
                        if (h != null) { try { h(); } catch { } }
                        return (IntPtr)1;   // саму клавишу съедаем — чтобы не нажать лишнего
                    }

                    // Отпускания клавиш НЕ глушим никогда: иначе Ctrl/Shift/Alt/Win, зажатые
                    // в момент гашения, остаются «нажатыми» навсегда — и клавиатура
                    // выглядит мёртвой (любая буква уходит как Ctrl+буква).
                    if (w == WM_KEYUP || w == WM_SYSKEYUP)
                        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

                    return (IntPtr)1;       // остальное глушим, пока спим
                }
            }
            catch { }
            return CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private IntPtr MsHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    if (_msHook == IntPtr.Zero) return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

                    if (Expired())
                    {
                        Disarm();
                        Log.Info("Мониторы: страховка отработала, хуки сняты");
                        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                    }

                    // Мышь будить не должна: событие глушим и, если экран успел включиться,
                    // гасим снова. Троттлим, чтобы не дёргать систему на каждое движение.
                    if ((DateTime.Now - _lastOff).TotalMilliseconds > 400) TurnOffRawAsync();
                    return (IntPtr)1;
                }
            }
            catch { }
            return CallNextHookEx(_msHook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            Disarm();
        }
    }
}

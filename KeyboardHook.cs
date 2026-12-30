using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DisplayManager
{
    /// <summary>
    /// Низкоуровневый хук клавиатуры (WH_KEYBOARD_LL) — обслуживает ТОЛЬКО цифры нумпада.
    ///
    /// Почему не RegisterHotKey: при выключенном NumLock Windows отдаёт нумпад как
    /// навигационные клавиши (NumPad3 → PgDn, NumPad1 → End, NumPad4 → ←), и зарегистрировать
    /// «PgDn» значит заодно повесить настоящий PgDn, а верхний ряд цифр вообще не отличить.
    /// Хук видит сырой скан-код, который от NumLock не зависит: нумпад 0–9 = 0x47–0x52,
    /// верхний ряд = 0x02–0x0B. Поэтому нумпад распознаётся точно и только он.
    ///
    /// Дополнительно: при Shift+NumPad Windows шлёт ФЕЙКОВОЕ отпускание Shift
    /// (flags содержит LLKHF_INJECTED), из-за чего и RegisterHotKey, и GetAsyncKeyState
    /// врут — Shift выглядит отпущенным. Поэтому состояние модификаторов ведём сами.
    /// </summary>
    internal sealed class KeyboardHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const uint LLKHF_INJECTED = 0x10;

        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;

        /// <summary>Сколько миллисекунд после события Shift считаем его зажатым.</summary>
        private const double ShiftGraceMs = 400;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private readonly HookProc _proc;
        private IntPtr _hook = IntPtr.Zero;
        private bool _disposed;

        // своё состояние модификаторов — не доверяем GetAsyncKeyState
        private bool _ctrlDown;
        private bool _shiftDown;
        private bool _altDown;
        private DateTime _lastShiftEvent = DateTime.MinValue;

        // какие цифры нумпада обслуживаем (остальные проходят мимо)
        private readonly HashSet<int> _activeDigits = new HashSet<int>();
        private readonly object _digitsLock = new object();

        /// <summary>Срабатывает на Ctrl+Shift+NumPadN или Ctrl+Alt+NumPadN (N — цифра 0..9).</summary>
        public event Action<int> NumpadDigit;

        /// <summary>Включён ли перехват (синхронизируется с настройкой хоткеев).</summary>
        public bool Enabled { get; set; }

        public KeyboardHook()
        {
            _proc = HookCallback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
                Log.Warn("Хук клавиатуры не установился, код " + Marshal.GetLastWin32Error());
            else
                Log.Info("Хук клавиатуры установлен (нумпад ловлю по скан-коду 0x47–0x52)");
        }

        /// <summary>Список цифр нумпада, которые перехватываем (1,2,3,4…). Пусто — хук пропускает всё.</summary>
        public void SetActiveDigits(IEnumerable<int> digits)
        {
            lock (_digitsLock)
            {
                _activeDigits.Clear();
                if (digits != null)
                    foreach (int d in digits)
                        if (d >= 0 && d <= 9) _activeDigits.Add(d);
            }
        }

        private bool IsActive(int digit)
        {
            lock (_digitsLock) return _activeDigits.Contains(digit);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                    if (down || up)
                    {
                        var info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        uint vk = info.vkCode;
                        bool injected = (info.flags & LLKHF_INJECTED) != 0;

                        TrackModifier(vk, down, injected);

                        if (down && Enabled)
                        {
                            int digit = NumpadDigitOf(info);
                            if (digit >= 0 && IsActive(digit))
                            {
                                bool ctrl = IsDown(VK_CONTROL, _ctrlDown);
                                bool shift = ShiftHeld();
                                bool alt = IsDown(VK_MENU, _altDown);

                                if (ctrl && (shift || alt))
                                {
                                    Log.Info("Нумпад " + digit + " (скан 0x" + info.scanCode.ToString("X2") +
                                             ", vk=" + vk + "): " + (shift ? "Ctrl+Shift" : "Ctrl+Alt"));

                                    var h = NumpadDigit;
                                    if (h != null) h(digit);
                                    return (IntPtr)1; // съедаем: ни игра, ни проводник клавишу не увидят
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("HookCallback", ex);
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>
        /// Ведём модификаторы сами. Фейковое (injected) отпускание Shift не считается
        /// отпусканием: физически палец ещё на клавише, это Windows готовит навигационный VK.
        /// Любое событие Shift обновляет _lastShiftEvent — по нему же работает окно ShiftGraceMs.
        /// </summary>
        private void TrackModifier(uint vk, bool down, bool injected)
        {
            if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT)
            {
                if (down) _shiftDown = true;
                else if (!injected) _shiftDown = false;
                _lastShiftEvent = DateTime.UtcNow;
            }
            else if (vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL)
            {
                _ctrlDown = down;
            }
            else if (vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU)
            {
                _altDown = down;
            }
        }

        private static bool IsDown(int vk, bool tracked)
        {
            return tracked || (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>
        /// Shift зажат. ВАЖНО: окно отсчитывается от ЛЮБОГО события Shift, а не только от
        /// injected-отпускания: Windows перед Shift+NumPad может прислать и обычный keyup
        /// без флага LLKHF_INJECTED, а GetAsyncKeyState в этот момент врёт (Shift «отпущен»).
        /// От отпускания Shift до нажатия цифры проходят миллисекунды — окно их покрывает.
        /// </summary>
        private bool ShiftHeld()
        {
            if (_shiftDown) return true;
            if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) return true;

            if (_lastShiftEvent != DateTime.MinValue &&
                (DateTime.UtcNow - _lastShiftEvent).TotalMilliseconds < ShiftGraceMs)
                return true;

            return false;
        }

        /// <summary>
        /// Какая цифра нумпада нажата (-1 — не нумпад).
        /// Решает ТОЛЬКО скан-код: он одинаков при любом NumLock и не пересекается
        /// с верхним рядом цифр (0x02–0x0B). Верхний ряд и PgDn/End/стрелки — не нумпад.
        /// </summary>
        private static int NumpadDigitOf(KBDLLHOOKSTRUCT info)
        {
            uint vk = info.vkCode;
            // верхний ряд цифр — никогда не нумпад, даже если скан-код совпал случайно
            if (vk >= 0x30 && vk <= 0x39) return -1;

            switch (info.scanCode)
            {
                case 0x52: return 0;   // NumPad0 (Ins)
                case 0x4F: return 1;   // NumPad1 (End)
                case 0x50: return 2;   // NumPad2 (↓)
                case 0x51: return 3;   // NumPad3 (PgDn)
                case 0x4B: return 4;   // NumPad4 (←)
                case 0x4C: return 5;   // NumPad5 (Clear)
                case 0x4D: return 6;   // NumPad6 (→)
                case 0x47: return 7;   // NumPad7 (Home)
                case 0x48: return 8;   // NumPad8 (↑)
                case 0x49: return 9;   // NumPad9 (PgUp)
            }
            return -1;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }
}

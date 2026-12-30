using System;
using System.Runtime.InteropServices;

namespace DisplayManager
{
    /// <summary>
    /// Низкоуровневый хук клавиатуры (WH_KEYBOARD_LL).
    ///
    /// Зачем: Windows при Shift+NumPad подменяет клавишу на навигационную и
    /// на время нажатия шлёт ФЕЙКОВОЕ отпускание Shift. Из-за этого и
    /// RegisterHotKey, и GetAsyncKeyState(VK_SHIFT) в момент клавиши врут —
    /// Shift выглядит отпущенным. Поэтому состояние модификаторов ведём сами
    /// по событиям хука + окно «Shift был недавно».
    /// </summary>
    internal sealed class KeyboardHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;

        /// <summary>Сколько миллисекунд после нажатия Shift считаем, что он «ещё зажат».</summary>
        private const double ShiftGraceMs = 800;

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
        private DateTime _shiftDownAt = DateTime.MinValue;

        /// <summary>Срабатывает на Ctrl+Shift+NumPad0..9 (цифра 0..9).</summary>
        public event Action<int> NumpadDigit;

        /// <summary>Включён ли перехват (синхронизируется с настройкой хоткея).</summary>
        public bool Enabled { get; set; }

        public KeyboardHook()
        {
            _proc = HookCallback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
                Log.Warn("Хук клавиатуры не установился, код " + Marshal.GetLastWin32Error());
            else
                Log.Info("Хук клавиатуры установлен (ловлю нумпад по скан-коду)");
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

                        // ведём модификаторы сами
                        if (vk == VK_SHIFT || vk == 0xA0 || vk == 0xA1)
                        {
                            _shiftDown = down;
                            // окно «Shift был недавно» отсчитываем от ЛЮБОГО события Shift:
                            // драйвер шлёт фейковый keyup прямо перед NumPad3 — от этого момента
                            // до нажатия 3 проходят миллисекунды, и окно его покрывает.
                            _shiftDownAt = DateTime.UtcNow;
                        }
                        else if (vk == VK_CONTROL)
                        {
                            _ctrlDown = down;
                        }

                        if (down)
                        {
                            int digit = NumpadDigitOf(info);
                            if (digit >= 0)
                            {
                                bool ctrl = _ctrlDown || (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                                bool shift = _shiftDown
                                             || (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0
                                             || (DateTime.UtcNow - _shiftDownAt).TotalMilliseconds < ShiftGraceMs;

                                Log.Info("Нумпад " + digit + ": vk=" + vk + " scan=0x" + info.scanCode.ToString("X2") +
                                         " flags=" + info.flags + " ctrl=" + ctrl + " shift=" + shift +
                                         " grace=" + (int)(DateTime.UtcNow - _shiftDownAt).TotalMilliseconds);

                                if (Enabled && ctrl && shift)
                                {
                                    var h = NumpadDigit;
                                    if (h != null) h(digit);
                                    return (IntPtr)1; // съедаем клавишу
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
        /// Какая цифра нумпада нажата (-1 — не нумпад).
        /// NumLock включён — приходит VK_NUMPAD0..9; выключен — навигационный VK,
        /// но скан-код всегда остаётся «нумпадовым», по нему и распознаём.
        /// </summary>
        private static int NumpadDigitOf(KBDLLHOOKSTRUCT info)
        {
            uint vk = info.vkCode;
            if (vk >= 0x60 && vk <= 0x69) return (int)(vk - 0x60);

            switch (info.scanCode)
            {
                case 0x52: return 0;   // Ins
                case 0x4F: return 1;   // End
                case 0x50: return 2;   // ↓
                case 0x51: return 3;   // PgDn
                case 0x4B: return 4;   // ←
                case 0x4C: return 5;   // Clear
                case 0x4D: return 6;   // →
                case 0x47: return 7;   // Home
                case 0x48: return 8;   // ↑
                case 0x49: return 9;   // PgUp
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

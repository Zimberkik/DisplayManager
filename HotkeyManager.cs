using System;
using System.Collections.Generic;
using System.Windows.Forms;
using DisplayManager.Native;

namespace DisplayManager
{
    /// <summary>Глобальные горячие клавиши через RegisterHotKey + скрытое message-only окно.</summary>
    internal sealed class HotkeyManager : NativeWindow, IDisposable
    {
        public const int ID_PRESET1 = 1;
        public const int ID_PRESET2 = 2;
        public const int ID_CURSOR = 3;
        public const int ID_EXPLORER = 4;
        public const int ID_MONITOROFF = 5;

        // дубли на Ctrl+Alt — на случай, если Ctrl+Shift+цифра занят железом/софтом клавиатуры
        public const int ID_PRESET1_ALT = 11;
        public const int ID_PRESET2_ALT = 12;
        public const int ID_CURSOR_ALT = 13;
        public const int ID_EXPLORER_ALT = 14;
        public const int ID_EXPLORER_PG = 15;   // NumPad3 при выключенном NumLock = PgDn
        public const int ID_EXPLORER_TOP = 16;  // верхний ряд 3
        public const int ID_MONITOROFF_ALT = 17; // Ctrl+Alt+4

        private readonly HashSet<int> _registered = new HashSet<int>();
        private bool _disposed;

        public event Action<int> Pressed;

        public HotkeyManager()
        {
            var cp = new CreateParams
            {
                Caption = "DisplayManagerHotkeyWindow",
                Parent = new IntPtr(-3), // HWND_MESSAGE
                Style = 0,
                ExStyle = 0
            };
            CreateHandle(cp);
        }

        public bool Register(int id, uint modifiers, uint vk)
        {
            Unregister(id);
            if (Win32.RegisterHotKey(Handle, id, modifiers | Win32.MOD_NOREPEAT, vk))
            {
                _registered.Add(id);
                Log.Info("Хоткей зарегистрирован: id=" + id + " " + DescribeMods(modifiers) + VkName(vk));
                return true;
            }
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            Log.Warn("Не удалось зарегистрировать хоткей id=" + id + " (" + DescribeMods(modifiers) + VkName(vk) + "), ошибка " + err);
            return false;
        }

        public void Unregister(int id)
        {
            if (_registered.Contains(id))
            {
                Win32.UnregisterHotKey(Handle, id);
                _registered.Remove(id);
            }
        }

        public void UnregisterAll()
        {
            foreach (int id in new List<int>(_registered)) Unregister(id);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                var h = Pressed;
                if (h != null)
                {
                    try { h(id); } catch (Exception ex) { Log.Error("Ошибка в обработчике хоткея", ex); }
                }
            }
            base.WndProc(ref m);
        }

        private static string DescribeMods(uint mods)
        {
            var parts = new List<string>();
            if ((mods & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((mods & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((mods & Win32.MOD_ALT) != 0) parts.Add("Alt");
            if ((mods & Win32.MOD_WIN) != 0) parts.Add("Win");
            return string.Join("+", parts) + "+";
        }

        private static string VkName(uint vk)
        {
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            return "VK" + vk;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            UnregisterAll();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}

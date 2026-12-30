using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using DisplayManager.Native;
using Microsoft.Win32;

namespace DisplayManager
{
    /// <summary>Невидимое окно: принимает WM_DISPLAYCHANGE / WM_POWERBROADCAST и служит для маршалинга в UI-поток.</summary>
    internal sealed class MessageWindow : Form
    {
        public event Action DisplayChanged;
        public event Action<int> PowerBroadcast;

        /// <summary>0 — экран выключен, 1 — включён, 2 — притушен (GUID_CONSOLE_DISPLAY_STATE).</summary>
        public event Action<int> DisplayStateChanged;

        private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        private const int PBT_POWERSETTINGCHANGE = 0x8013;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSetting, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        private IntPtr _powerNotify = IntPtr.Zero;

        public MessageWindow()
        {
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(-32000, -32000, 1, 1);
            // создаём handle не показывая окно
            var _ = Handle;

            try
            {
                var g = GUID_CONSOLE_DISPLAY_STATE;
                _powerNotify = RegisterPowerSettingNotification(Handle, ref g, 0);
                if (_powerNotify == IntPtr.Zero)
                    Log.Warn("Слежение за состоянием экрана не включилось, код " + Marshal.GetLastWin32Error());
                else
                    Log.Info("Слежение за состоянием экрана включено");
            }
            catch (Exception ex) { Log.Warn("Display state notify: " + ex.Message); }
        }

        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(false);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32.WM_DISPLAYCHANGE)
            {
                var h = DisplayChanged;
                if (h != null) { try { h(); } catch (Exception ex) { Log.Error("DisplayChanged", ex); } }
            }
            else if (m.Msg == Win32.WM_POWERBROADCAST)
            {
                if (m.WParam.ToInt32() == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                {
                    try
                    {
                        var g = (Guid)Marshal.PtrToStructure(m.LParam, typeof(Guid));
                        if (g == GUID_CONSOLE_DISPLAY_STATE)
                        {
                            int state = Marshal.ReadByte(m.LParam, 20);
                            Log.Info("Экран: " + (state == 0 ? "выключен" : state == 1 ? "включён" : "притушен"));
                            var ds = DisplayStateChanged;
                            if (ds != null) ds(state);
                        }
                    }
                    catch (Exception ex) { Log.Warn("Display state: " + ex.Message); }
                }

                var h = PowerBroadcast;
                if (h != null) { try { h(m.WParam.ToInt32()); } catch (Exception ex) { Log.Error("PowerBroadcast", ex); } }
            }
            base.WndProc(ref m);
        }
    }

    internal static class Program
    {
        private const string MutexName = "Global\\ZimSoft_DisplayManager_1";
        private const string ShowEventName = "Global\\ZimSoft_DisplayManager_Show";

        internal static AppConfig Config;
        internal static MessageWindow Window;
        internal static HotkeyManager Hotkeys;
        internal static KeyboardHook NumpadHook;
        internal static CursorLock CursorLock;
        internal static LockOverlayManager Overlays;
        internal static MonitorPower ScreenOff;
        internal static NotifyIcon Tray;
        internal static SettingsForm Settings;

        private static Mutex _mutex;
        /// <summary>Отсчёт перед гашением мониторов (Ctrl+Shift+4).</summary>
        private static System.Windows.Forms.Timer _screenOffTimer;
        private static EventWaitHandle _showEvent;
        private static System.Windows.Forms.Timer _displayDebounce;
        private static DateTime _lastLayoutFix = DateTime.MinValue;
        private static DateTime _lastTopologyChange = DateTime.MinValue;
        private static bool _sessionLocked;
        private static System.Windows.Forms.Timer _lockWatch;
        private static string _lockSignature = "";

        [STAThread]
        private static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0] == "--selftest")
            {
                RunSelfTest();
                return;
            }

            // иконка для exe/ярлыков — рисуется тем же кодом, что и трей
            if (args != null && args.Length > 0 && args[0] == "--make-icon")
            {
                string path = args.Length > 1 ? args[1] : Path.Combine(AppPaths.ExeDir, "app.ico");
                TrayIconFactory.Save(path);
                return;
            }

            // аварийный сторож: задача от SYSTEM чистит конфиг службы локскрина
            if (args != null && args.Length > 0 && args[0] == "--lockguard")
            {
                LockStubs.GuardRun();
                return;
            }

            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set();
                }
                catch { }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

            // любая ошибка в UI-потоке — в лог, а не в падение процесса
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                Log.Error("UI-исключение", e.Exception);
                try { Balloon("Ошибка: " + e.Exception.Message, ToolTipIcon.Error); } catch { }
            };

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                Log.Error("Необработанное исключение", e.ExceptionObject as Exception);

            // рабочая папка = папка exe, иначе дочерние процессы (schtasks) могут получить «Access denied»
            try { Directory.SetCurrentDirectory(AppPaths.ExeDir); } catch { }

            Config = AppConfig.Load();
            Log.Info("=== DisplayManager старт === exe=" + AppPaths.ExeDir);

            Window = new MessageWindow();
            Window.DisplayChanged += OnDisplayChanged;
            Window.PowerBroadcast += OnPowerBroadcast;

            CursorLock = new CursorLock();
            CursorLock.StateChanged += OnCursorStateChanged;

            Overlays = new LockOverlayManager(Window);
            Overlays.Preload(Config.OverlayImages);

            ScreenOff = new MonitorPower();
            ScreenOff.Woke += () =>
            {
                // мониторам нужно время проснуться: CCD-вызовы сразу после гашения/включения
                // могут дёрнуть топологию и заставить spacedesk переподключаться
                try
                {
                    Window.BeginInvoke(new Action(() =>
                    {
                        var t = new System.Windows.Forms.Timer { Interval = 1500 };
                        t.Tick += (s, e) =>
                        {
                            t.Stop();
                            t.Dispose();
                            EnsureLayout("после пробуждения экрана");
                        };
                        t.Start();
                    }));
                }
                catch { }
            };
            Window.DisplayStateChanged += state =>
            {
                try { if (ScreenOff != null) ScreenOff.OnDisplayState(state); } catch { }
            };

            BuildTray();

            Hotkeys = new HotkeyManager();
            Hotkeys.Pressed += OnHotkey;
            ApplyHotkeys();

            NumpadHook = new KeyboardHook { Enabled = Config.HotkeysEnabled };
            NumpadHook.NumpadDigit += digit =>
            {
                // из хука нельзя блокировать поток — уводим работу в очередь UI-потока
                try
                {
                    Window.BeginInvoke(new Action(() =>
                    {
                        Log.Info("Нумпад " + digit + " пойман");
                        if (!Config.HotkeysEnabled) return;
                        if (digit == 1 && Config.HotkeyPreset1) ApplyPreset(1);
                        else if (digit == 2 && Config.HotkeyPreset2) ApplyPreset(2);
                        else if (digit == 3 && Config.HotkeyExplorer)
                        {
                            Toast.Show("Explorer перезапускается…", Theme.Accent);
                            RestartExplorer();
                        }
                        else if (digit == 4 && Config.HotkeyMonitorOff)
                        {
                            ScreenOffDelayed();
                        }
                    }));
                }
                catch (Exception ex) { Log.Error("Нумпад dispatch", ex); }
            };

            EnsureMainMonitor();
            Overlays.Preload(Config.OverlayImages);

            // заглушки на экране блокировки: конфиг службы VoidVolker собираем в фоне
            System.Threading.Tasks.Task.Run(() => LockStubs.Sync());

            // ставим задачу автозапуска чуть позже: во время инициализации WinForms
            // CreateProcess для schtasks с /RL HIGHEST отваливается с ACCESS_DENIED
            var autoTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            autoTimer.Tick += (s, e) =>
            {
                autoTimer.Stop();
                autoTimer.Dispose();
                System.Threading.Tasks.Task.Run(() => HandleAutostartFlag());
            };
            autoTimer.Start();

            SystemEvents.SessionSwitch += OnSessionSwitch;

            _displayDebounce = new System.Windows.Forms.Timer { Interval = 1500 };
            _displayDebounce.Tick += (s, e) =>
            {
                _displayDebounce.Stop();
                EnsureLayout("после смены топологии");
                System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
            };

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var waiter = new Thread(() =>
            {
                while (true)
                {
                    _showEvent.WaitOne();
                    try { Window.BeginInvoke(new Action(ShowSettings)); } catch { break; }
                }
            }) { IsBackground = true };
            waiter.Start();

            if (Config.CursorLockOnStartup)
            {
                var p = DisplayService.FindPrimary(DisplayService.GetActiveMonitors());
                if (p != null) CursorLock.Enable(new Rectangle(p.X, p.Y, p.Width, p.Height));
            }

            Log.Info("Инициализация завершена");
            Application.Run(new ApplicationContext());
        }

        /// <summary>Установщик кладёт рядом с exe autostart.flag — здесь ставим задачу уже без повышения прав.</summary>
        private static void HandleAutostartFlag()
        {
            try
            {
                string flag = Path.Combine(AppPaths.ExeDir, "autostart.flag");
                if (!File.Exists(flag)) return;

                if (Autostart.IsEnabled())
                {
                    // задача уже есть — не трогаем (чтобы не понизить HighestAvailable)
                    Log.Info("Автозапуск уже настроен, флаг убран");
                    File.Delete(flag);
                    return;
                }

                string msg;
                bool ok = Autostart.Enable(out msg);
                Log.Info("Автозапуск из установщика: " + ok + " — " + msg);
                if (ok) File.Delete(flag);
            }
            catch (Exception ex)
            {
                Log.Error("autostart.flag", ex);
            }
        }

        /// <summary>Диагностика запуска дочерних процессов: DisplayManager.exe --selftest</summary>
        private static void RunSelfTest()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("cwd=" + Environment.CurrentDirectory);
            sb.AppendLine("exe=" + Environment.ProcessPath);
            sb.AppendLine("sysdir=" + Environment.SystemDirectory);

            string full = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            sb.AppendLine("full schtasks exists=" + File.Exists(full));

            // ВАЖНО: только запросы. Раньше здесь создавались тестовые задачи
            // (DMT_L/DMT_H/...) с запуском cmd.exe по ONLOGON — они оставались в системе
            // и при каждом входе открывали висящее окно cmd. Больше никаких /Create.
            TryStart(sb, "1 bare /Query", "schtasks.exe", "/Query /TN DisplayManager");
            TryStart(sb, "2 full /Query", full, "/Query /TN DisplayManager");

            try { Directory.SetCurrentDirectory(AppPaths.ExeDir); } catch { }
            TryStart(sb, "3 after SetCwd /Query", "schtasks.exe", "/Query /TN DisplayManager");

            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "dm-selftest.txt"), sb.ToString()); } catch { }
        }

        private static void TryStart(System.Text.StringBuilder sb, string label, string file, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetTempPath()
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    sb.AppendLine(label + " -> exit=" + p.ExitCode + " " + (o + e).Trim());
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine(label + " -> EX " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ------------------------------------------------------------- трей
        private static void BuildTray()
        {
            Tray = new NotifyIcon
            {
                Icon = TrayIconFactory.Create(),
                Text = "DisplayManager",
                Visible = true,
                ContextMenuStrip = BuildMenu()
            };
            Tray.DoubleClick += (s, e) => ShowSettings();
        }

        internal static ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false };

            var p1 = new ToolStripMenuItem("Пресет 1 — только основной" + (Config.HotkeysEnabled && Config.HotkeyPreset1 ? "   (Ctrl+Shift+1)" : ""));
            p1.Click += (s, e) => ApplyPreset(1);
            menu.Items.Add(p1);

            var p2 = new ToolStripMenuItem("Пресет 2 — все мониторы" + (Config.HotkeysEnabled && Config.HotkeyPreset2 ? "   (Ctrl+Shift+2)" : ""));
            p2.Click += (s, e) => ApplyPreset(2);
            menu.Items.Add(p2);

            var cur = new ToolStripMenuItem("Запереть мышь на основном" + (Config.HotkeysEnabled && Config.HotkeyCursor ? "   (Ctrl+Shift+P)" : ""))
            {
                Checked = CursorLock != null && CursorLock.Active
            };
            cur.Click += (s, e) => ToggleCursorLock();
            menu.Items.Add(cur);

            var expl = new ToolStripMenuItem("Перезапустить Explorer" + (Config.HotkeysEnabled && Config.HotkeyExplorer ? "   (Ctrl+Shift+3)" : ""));
            expl.Click += (s, e) => RestartExplorer();
            menu.Items.Add(expl);

            var lockStubs = new ToolStripMenuItem("Заглушки на экране блокировки")
            {
                Checked = Config.LockStubsEnabled
            };
            lockStubs.Click += (s, e) => ToggleLockStubs();
            menu.Items.Add(lockStubs);

            var monitorsOff = new ToolStripMenuItem("Погасить мониторы через 3 с" +
                (Config.HotkeysEnabled && Config.HotkeyMonitorOff ? "   (Ctrl+Shift+4)" : ""));
            monitorsOff.Click += (s, e) => ScreenOffDelayed();
            menu.Items.Add(monitorsOff);

            menu.Items.Add(new ToolStripSeparator());

            var save1 = new ToolStripMenuItem("Перезаписать пресет 1 текущей раскладкой");
            save1.Click += (s, e) => SavePreset(1);
            menu.Items.Add(save1);

            var save2 = new ToolStripMenuItem("Перезаписать пресет 2 текущей раскладкой");
            save2.Click += (s, e) => SavePreset(2);
            menu.Items.Add(save2);

            menu.Items.Add(new ToolStripSeparator());

            var settings = new ToolStripMenuItem("Настройки…");
            settings.Click += (s, e) => ShowSettings();
            menu.Items.Add(settings);

            var log = new ToolStripMenuItem("Открыть лог");
            log.Click += (s, e) => OpenLog();
            menu.Items.Add(log);

            menu.Items.Add(new ToolStripSeparator());

            var exit = new ToolStripMenuItem("Выход");
            exit.Click += (s, e) => ExitApp();
            menu.Items.Add(exit);

            return menu;
        }

        internal static void RefreshMenu()
        {
            if (Tray != null) Tray.ContextMenuStrip = BuildMenu();
        }

        // ------------------------------------------------------------- действия

        internal static void ApplyPreset(int number)
        {
            var preset = number == 1 ? Config.Preset1 : Config.Preset2;
            string error;
            bool ok;

            if (preset != null && !preset.IsEmpty)
            {
                ok = DisplayService.ApplyPreset(preset, out error);
                if (!ok)
                {
                    Log.Warn("Пресет " + number + " не применился (" + error + "), пробую встроенный режим");
                    ok = number == 1
                        ? DisplayService.ApplyOnlyPrimary(Config.MainTargetKey, out error)
                        : DisplayService.ApplyExtendAll(out error);
                }
            }
            else if (number == 1)
            {
                ok = DisplayService.ApplyOnlyPrimary(Config.MainTargetKey, out error);
            }
            else
            {
                ok = DisplayService.ApplyExtendAll(out error);
            }

            if (ok) RunEnforcePrimary("после пресета " + number);

            _lastTopologyChange = DateTime.Now;
            Balloon(ok ? "Пресет " + number + " применён" : "Пресет " + number + " не применился: " + error, ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
            if (!ok) Log.Warn("Пресет " + number + ": " + error);

            RefreshMenu();
            if (Settings != null && Settings.Visible) Settings.ReloadMonitors();
        }

        internal static void SavePreset(int number)
        {
            var snap = DisplayService.CaptureSnapshot(number == 1 ? "Только основной" : "Все мониторы");
            if (snap.IsEmpty)
            {
                Balloon("Не удалось снять раскладку", ToolTipIcon.Warning);
                return;
            }
            if (number == 1) Config.Preset1 = snap; else Config.Preset2 = snap;
            Config.Save();
            Balloon("Пресет " + number + " сохранён (" + snap.Paths.Count + " монит.)", ToolTipIcon.Info);
            if (Settings != null && Settings.Visible) Settings.ReloadAll();
        }

        internal static void ToggleCursorLock()
        {
            var monitors = DisplayService.GetActiveMonitors();
            var primary = DisplayService.FindPrimary(monitors);
            if (primary == null) return;

            if (CursorLock.Active) CursorLock.Disable();
            else
            {
                CursorLock.Enable(new Rectangle(primary.X, primary.Y, primary.Width, primary.Height));
            }
            RefreshMenu();
        }

        private static void OnCursorStateChanged(bool active)
        {
            try
            {
                if (Tray != null) Tray.Text = active ? "DisplayManager — мышь заперта" : "DisplayManager";
            }
            catch { }

            Toast.Show(active ? "Мышь заперта" : "Мышь отпущена",
                active ? Theme.Orange : Theme.Green);
        }

        /// <summary>Перезапуск оболочки: убиваем explorer.exe и ждём, пока Windows поднимет его сама.</summary>
        internal static void RestartExplorer()
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    Log.Info("Перезапуск explorer.exe");
                    int killed = 0;
                    foreach (var p in Process.GetProcessesByName("explorer"))
                    {
                        try { p.Kill(); killed++; }
                        catch (Exception ex) { Log.Warn("не удалось закрыть explorer: " + ex.Message); }
                    }

                    bool back = false;
                    for (int i = 0; i < 40; i++)
                    {
                        Thread.Sleep(100);
                        if (Process.GetProcessesByName("explorer").Length > 0) { back = true; break; }
                    }

                    if (!back)
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                        Log.Info("explorer.exe запущен вручную");
                    }
                    else
                    {
                        Log.Info("explorer.exe поднялся сам (закрыто: " + killed + ")");
                    }

                    try
                    {
                        Window.BeginInvoke(new Action(() =>
                        {
                            if (Tray != null) { Tray.Visible = false; Tray.Visible = true; }
                            Balloon("Explorer перезапущен", ToolTipIcon.Info);
                        }));
                    }
                    catch { }
                }
                catch (Exception ex)
                {
                    Log.Error("Перезапуск Explorer", ex);
                }
            });
        }

        internal static void ApplyHotkeys()
        {
            if (Hotkeys == null) return;
            Hotkeys.UnregisterAll();

            if (Config.HotkeysEnabled)
            {
                if (Config.HotkeyPreset1)
                {
                    Hotkeys.Register(HotkeyManager.ID_PRESET1, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x31); // 1
                    Hotkeys.Register(HotkeyManager.ID_PRESET1_ALT, Win32.MOD_CONTROL | Win32.MOD_ALT, 0x31);
                }
                if (Config.HotkeyPreset2)
                {
                    Hotkeys.Register(HotkeyManager.ID_PRESET2, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x32); // 2
                    Hotkeys.Register(HotkeyManager.ID_PRESET2_ALT, Win32.MOD_CONTROL | Win32.MOD_ALT, 0x32);
                }
                if (Config.HotkeyCursor)
                {
                    Hotkeys.Register(HotkeyManager.ID_CURSOR, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x50);   // P
                    Hotkeys.Register(HotkeyManager.ID_CURSOR_ALT, Win32.MOD_CONTROL | Win32.MOD_ALT, 0x50);
                }
                if (Config.HotkeyExplorer)
                {
                    // нумпад в разных режимах отдаёт разные VK — ловим все
                    Hotkeys.Register(HotkeyManager.ID_EXPLORER, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x63); // NumPad3 (NumLock on)
                    Hotkeys.Register(HotkeyManager.ID_EXPLORER_ALT, Win32.MOD_CONTROL | Win32.MOD_ALT, 0x63);
                    Hotkeys.Register(HotkeyManager.ID_EXPLORER_PG, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x22); // NumPad3 (NumLock off) = PgDn
                    Hotkeys.Register(HotkeyManager.ID_EXPLORER_TOP, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x33); // верхний ряд 3
                }
                if (Config.HotkeyMonitorOff)
                {
                    // заглавный ряд 4; нумпад4 ловит KeyboardHook по скан-коду
                    Hotkeys.Register(HotkeyManager.ID_MONITOROFF, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x34);
                    Hotkeys.Register(HotkeyManager.ID_MONITOROFF_ALT, Win32.MOD_CONTROL | Win32.MOD_ALT, 0x34);
                }
            }

            if (NumpadHook != null) NumpadHook.Enabled = Config.HotkeysEnabled;
        }

        private static void OnHotkey(int id)
        {
            switch (id)
            {
                case HotkeyManager.ID_PRESET1:
                case HotkeyManager.ID_PRESET1_ALT: ApplyPreset(1); break;
                case HotkeyManager.ID_PRESET2:
                case HotkeyManager.ID_PRESET2_ALT: ApplyPreset(2); break;
                case HotkeyManager.ID_CURSOR:
                case HotkeyManager.ID_CURSOR_ALT: ToggleCursorLock(); break;
                case HotkeyManager.ID_EXPLORER:
                case HotkeyManager.ID_EXPLORER_ALT:
                case HotkeyManager.ID_EXPLORER_PG:
                case HotkeyManager.ID_EXPLORER_TOP: RestartExplorer(); break;
                case HotkeyManager.ID_MONITOROFF:
                case HotkeyManager.ID_MONITOROFF_ALT: ScreenOffDelayed(); break;
            }
        }

        /// <summary>Гасим все мониторы; будит нажатие клавиши (мышь глушится).</summary>
        internal static void ScreenOffNow()
        {
            try
            {
                if (ScreenOff != null) ScreenOff.TurnOff();
            }
            catch (Exception ex) { Log.Error("ScreenOffNow", ex); }
        }

        /// <summary>
        /// Ctrl+Shift+4: сначала плашка «выключу через 3 с», само гашение — через 3 секунды.
        /// Повторное нажатие в эти 3 с отменяет отсчёт и начинает его заново.
        /// Таймер WinForms — чтобы гашение шло в UI-потоке: низкоуровневые хуки
        /// (мышь/клавиатура) встают только в потоке с циклом сообщений.
        /// </summary>
        internal static void ScreenOffDelayed()
        {
            try
            {
                if (_screenOffTimer == null)
                {
                    _screenOffTimer = new System.Windows.Forms.Timer { Interval = 3000 };
                    _screenOffTimer.Tick += (s, e) =>
                    {
                        _screenOffTimer.Stop();
                        ScreenOffNow();
                    };
                }

                _screenOffTimer.Stop();
                _screenOffTimer.Start();
                Toast.Show("Мониторы выключатся через 3 с", Theme.Accent);
                Log.Info("Мониторы погаснут через 3 с");
            }
            catch (Exception ex) { Log.Error("ScreenOffDelayed", ex); }
        }

        /// <summary>Пересобрать конфиг службы локскрина в фоне.</summary>
        internal static void SyncLockStubs()
        {
            System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
        }

        // ------------------------------------------------------------- события системы

        private static void OnDisplayChanged()
        {
            // пока мониторы погашены, любые CCD-вызовы могут разбудить экран — не трогаем
            if (ScreenOff != null && ScreenOff.Active) return;

            // Windows при смене топологии сыплет несколько сообщений — ждём тишины
            if ((DateTime.Now - _lastTopologyChange).TotalMilliseconds < 800) return;

            try
            {
                if (_displayDebounce != null)
                {
                    _displayDebounce.Stop();
                    _displayDebounce.Start();
                }
            }
            catch { }
        }

        /// <summary>
        /// Главное правило: ВСЕГДА EXTEND со всеми подключёнными мониторами,
        /// основной — в (0,0) и, значит, главный. Если подключён один — остаётся один.
        /// </summary>
        private static void EnsureLayout(string reason)
        {
            try
            {
                // пока мониторы погашены — никаких CCD-вызовов: SetDisplayConfig включает экран
                if (ScreenOff != null && ScreenOff.Active)
                {
                    Log.Info("EnsureLayout пропущен: мониторы погашены (" + reason + ")");
                    return;
                }

                var monitors = DisplayService.GetActiveMonitors();
                var main = DisplayService.FindByKey(monitors, Config.MainTargetKey);

                // Windows при пропаже монитора уходит в «только этот экран» —
                // если основной выпал, возвращаем EXTEND со всеми подключёнными
                if (main == null && DisplayService.CountConnected() > 1 &&
                    (DateTime.Now - _lastLayoutFix).TotalSeconds > 3)
                {
                    _lastLayoutFix = DateTime.Now;
                    string err;
                    Log.Info("Основной монитор выпал — возвращаю EXTEND (" + reason + ")");
                    if (DisplayService.ApplyExtendAll(out err))
                    {
                        _lastTopologyChange = DateTime.Now;
                        monitors = DisplayService.GetActiveMonitors();
                        main = DisplayService.FindByKey(monitors, Config.MainTargetKey);
                    }
                    else
                    {
                        Log.Warn("EXTEND не удался: " + err);
                    }
                }

                if (main != null && Config.EnforcePrimary)
                    DisplayService.EnforcePrimary(Config.MainTargetKey, out _);

                if (Overlays.IsVisible)
                {
                    Overlays.Hide();
                    var m2 = DisplayService.GetActiveMonitors();
                    Overlays.Show(m2, DisplayService.FindPrimary(m2));
                }

                if (Settings != null && Settings.Visible) Settings.ReloadMonitors();
            }
            catch (Exception ex)
            {
                Log.Error("EnsureLayout", ex);
            }
        }

        private static void RunEnforcePrimary(string reason)
        {
            if (!Config.EnforcePrimary) return;
            if (string.IsNullOrEmpty(Config.MainTargetKey)) { EnsureMainMonitor(); return; }

            string error;
            bool moved = DisplayService.EnforcePrimary(Config.MainTargetKey, out error);
            if (moved)
            {
                Log.Info("Основной монитор возвращён в (0,0) " + reason);
                _lastTopologyChange = DateTime.Now;
            }
            else if (!string.IsNullOrEmpty(error) && error != "основной монитор не активен")
            {
                Log.Warn("EnforcePrimary (" + reason + "): " + error);
            }

            if (Overlays.IsVisible)
            {
                Overlays.Hide();
                var monitors = DisplayService.GetActiveMonitors();
                Overlays.Show(monitors, DisplayService.FindPrimary(monitors));
            }

            if (Settings != null && Settings.Visible) Settings.ReloadMonitors();
        }

        private static void OnPowerBroadcast(int wParam)
        {
            if (wParam == Win32.PBT_APMRESUMEAUTOMATIC || wParam == Win32.PBT_APMRESUMESUSPEND)
            {
                Log.Info("Пробуждение из сна");
                _lastTopologyChange = DateTime.MinValue;
                EnsureLayout("после пробуждения");

                if (_sessionLocked && Config.OverlaysEnabled)
                {
                    var monitors = DisplayService.GetActiveMonitors();
                    Overlays.Show(monitors, DisplayService.FindPrimary(monitors));
                }
            }
            else if (wParam == Win32.PBT_APMSUSPEND)
            {
                Log.Info("Уход в сон");
                if (CursorLock.Active) CursorLock.Disable();
            }
        }

        private static void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                _sessionLocked = true;
                if (Config.OverlaysEnabled)
                {
                    var monitors = DisplayService.GetActiveMonitors();
                    Overlays.Show(monitors, DisplayService.FindPrimary(monitors));
                }

                // на локскрине картинки рисует служба — конфиг должен быть свежим
                StartLockWatch();
                System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                _sessionLocked = false;
                StopLockWatch();
                Overlays.Hide();
                if (CursorLock.Active) CursorLock.Disable();
                System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
            }
        }

        // ------------------------------------------------------------- локскрин

        /// <summary>
        /// Сторож на экране блокировки: если раскладка поменялась, пока мы заперты
        /// (телефон отвалился, монитор переехал), координаты в конфиге службы устаревают.
        /// Тогда гасим картинки и пересобираем конфиг — чтобы ничего не наехало на основной.
        /// </summary>
        private static void StartLockWatch()
        {
            try
            {
                _lockSignature = LockStubs.LayoutSignature();
                if (_lockWatch == null)
                {
                    _lockWatch = new System.Windows.Forms.Timer { Interval = 2000 };
                    _lockWatch.Tick += (s, e) => LockWatchTick();
                }
                _lockWatch.Start();
            }
            catch (Exception ex) { Log.Error("StartLockWatch", ex); }
        }

        private static void StopLockWatch()
        {
            try { if (_lockWatch != null) _lockWatch.Stop(); } catch { }
        }

        private static void LockWatchTick()
        {
            try
            {
                if (!_sessionLocked) { StopLockWatch(); return; }

                if (File.Exists(LockStubs.PanicFlag))
                {
                    Log.Warn("Найден no-stubs.flag — гашу заглушки локскрина");
                    StopLockWatch();
                    LockStubs.KillWallpapers();
                    System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
                    return;
                }

                string sig = LockStubs.LayoutSignature();
                if (sig == _lockSignature) return;

                Log.Warn("Раскладка изменилась на экране блокировки — гашу картинки и пересобираю конфиг");
                _lockSignature = sig;
                LockStubs.KillWallpapers();
                System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
            }
            catch (Exception ex) { Log.Error("LockWatchTick", ex); }
        }

        internal static void ToggleLockStubs()
        {
            Config.LockStubsEnabled = !Config.LockStubsEnabled;
            Config.Save();
            RefreshMenu();
            Balloon(Config.LockStubsEnabled ? "Заглушки на локскрине включены" : "Заглушки на локскрине выключены", ToolTipIcon.Info);
            System.Threading.Tasks.Task.Run(() => LockStubs.Sync());
            if (Settings != null && Settings.Visible) Settings.ReloadAll();
        }

        // ------------------------------------------------------------- прочее

        internal static void EnsureMainMonitor()
        {
            var monitors = DisplayService.GetActiveMonitors();
            var primary = DisplayService.FindPrimary(monitors);
            if (primary == null) return;

            if (string.IsNullOrEmpty(Config.MainTargetKey))
            {
                Config.MainTargetKey = primary.Key;
                Config.MainTargetId = primary.TargetId;
                Config.MainMonitorName = primary.Name;
                Config.Save();
                Log.Info("Основной монитор зафиксирован: " + primary.Name + " (" + primary.Key + ")");
            }
            else if (Config.MainTargetId != primary.TargetId)
            {
                Log.Warn("Основной монитор по координатам (" + primary.Name + ") не совпадает с настройкой (" + Config.MainMonitorName + ")");
            }
        }

        internal static void SetMainMonitor(MonitorInfo m)
        {
            Config.MainTargetKey = m.Key;
            Config.MainTargetId = m.TargetId;
            Config.MainMonitorName = m.Name;
            Config.Save();
            Balloon("Основной монитор: " + m.Title, ToolTipIcon.Info);
            Log.Info("Основной монитор переключён на " + m.Name);
        }

        internal static void ShowSettings()
        {
            try
            {
                if (Settings == null || Settings.IsDisposed) Settings = new SettingsForm();
                Settings.ReloadAll();
                Settings.Show();
                Settings.BringToFront();
                Settings.Activate();
                Settings.WindowState = FormWindowState.Normal;
            }
            catch (Exception ex) { Log.Error("Не удалось открыть настройки", ex); }
        }

        internal static void OpenLog()
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + Log.FilePath + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Не удалось открыть лог", ex); }
        }

        internal static void Balloon(string text, ToolTipIcon icon)
        {
            if (!Config.ShowBalloonOnAction) return;
            Toast.Show(text, icon == ToolTipIcon.Error ? Theme.Red
                : icon == ToolTipIcon.Warning ? Theme.Orange
                : Theme.Accent);
        }

        internal static void ExitApp()
        {
            Log.Info("=== выход ===");
            try
            {
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                StopLockWatch();
                if (Hotkeys != null) Hotkeys.Dispose();
                if (NumpadHook != null) NumpadHook.Dispose();
                if (CursorLock != null) CursorLock.Dispose();
                if (Overlays != null) Overlays.Dispose();
                if (ScreenOff != null) ScreenOff.Dispose();
                if (Tray != null) { Tray.Visible = false; Tray.Dispose(); }
            }
            catch { }
            Application.Exit();
        }
    }

    /// <summary>
    /// Иконка приложения — картинка Zimberkik (app.png), вшитая в exe.
    /// Трей, заголовок окна и ярлыки берут ОДИН и тот же app.ico из ресурсов,
    /// поэтому разойтись они физически не могут.
    /// </summary>
    internal static class TrayIconFactory
    {
        private const string IcoResource = "DisplayManager.app.ico";
        private const string PngResource = "DisplayManager.app.png";

        // Icon лениво читает данные из потока — держим поток живым до конца процесса
        private static MemoryStream _icoStream;
        private static Bitmap _logo;

        private static MemoryStream IcoStream()
        {
            if (_icoStream == null)
            {
                Stream s = typeof(TrayIconFactory).Assembly.GetManifestResourceStream(IcoResource);
                if (s == null) throw new InvalidOperationException("в exe нет ресурса " + IcoResource);
                var ms = new MemoryStream();
                s.CopyTo(ms);
                s.Dispose();
                _icoStream = ms;
            }
            _icoStream.Position = 0;
            return _icoStream;
        }

        /// <summary>Иконка для трея — размер, который Windows просит под текущий DPI.</summary>
        public static Icon Create()
        {
            return Create(Math.Max(16, SystemInformation.SmallIconSize.Width));
        }

        public static Icon Create(int size)
        {
            if (size < 16) size = 16;
            if (size > 256) size = 256;
            return new Icon(IcoStream(), size, size);
        }

        /// <summary>Логотип для заголовка окна — тот же исходник, но PNG (чистая альфа на любом DPI).</summary>
        public static Bitmap Logo()
        {
            if (_logo == null)
            {
                Stream s = typeof(TrayIconFactory).Assembly.GetManifestResourceStream(PngResource);
                if (s == null) return null;
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    s.Dispose();
                    ms.Position = 0;
                    _logo = new Bitmap(ms);
                }
            }
            return _logo;
        }

        /// <summary>Копирует вшитый .ico на диск (--make-icon) — байт в байт как в exe.</summary>
        public static void Save(string path)
        {
            using (var fs = File.Create(path)) IcoStream().CopyTo(fs);
        }
    }
}
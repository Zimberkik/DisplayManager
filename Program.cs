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

        /// <summary>Сессия заблокирована (локскрин открыт).</summary>
        internal static bool SessionLocked { get { return _sessionLocked; } }
        private static System.Windows.Forms.Timer _lockWatch;
        private static string _lockSignature = "";

        /// <summary>Последняя сохранённая раскладка иконок рабочего стола (кэш icons.json).</summary>
        internal static IconLayout Icons;

        // --- слежка за иконками: автозапоминание, когда двигаешь сам
        private static System.Windows.Forms.Timer _iconWatch;
        private static string _iconWatchKey = "";
        private static int _iconWatchStable;
        private static bool _iconWatchSaved;
        private static DateTime _iconRestoreAt = DateTime.MinValue;
        private static DateTime _iconTopologyAt = DateTime.MinValue;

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

            // диагностика: снять раскладку иконок и распечатать (ничего не меняет)
            if (args != null && args.Length > 0 && args[0] == "--icons-dump")
            {
                DumpIcons();
                return;
            }

            // самотест записи: снять раскладку и расставить теми же координатами (идемпотентно)
            if (args != null && args.Length > 0 && args[0] == "--icons-selftest")
            {
                IconsSelfTest();
                return;
            }

            // план без записи: куда переедут иконки с чужих мониторов
            if (args != null && args.Length > 0 && args[0] == "--icons-plan")
            {
                IconsPlan();
                return;
            }

            // диагностика интерфейса: отрисовать окно настроек в PNG (окно за экраном, никому не мешает)
            if (args != null && args.Length > 0 && args[0] == "--ui-shot")
            {
                UiShot(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "dm-settings.png"));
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
                        else if (digit == 5 && Config.HotkeyIconsRestore)
                        {
                            RestoreIcons("по хоткею Ctrl+Shift+Num5", true);
                        }
                    }));
                }
                catch (Exception ex) { Log.Error("Нумпад dispatch", ex); }
            };

            // регистрируем буквенные хоткеи и говорим хуку, какие цифры нумпада обслуживать
            ApplyHotkeys();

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

            // иконки рабочего стола: на старте либо возвращаем сохранённую раскладку,
            // либо (первый запуск) запоминаем ту, что есть сейчас
            var iconsStart = new System.Windows.Forms.Timer { Interval = 6000 };
            iconsStart.Tick += (s, e) =>
            {
                iconsStart.Stop();
                iconsStart.Dispose();
                Icons = DesktopIcons.Load();
                if (Icons == null || Icons.IsEmpty)
                    Log.Info("Иконки: сохранённой раскладки нет — разложи иконки и нажми «Запомнить»");

                // иконки сами НЕ расставляются: только вручную (меню трея, кнопка, Ctrl+Shift+Num5)
                StartIconWatcher();
            };
            iconsStart.Start();

            SystemEvents.SessionSwitch += OnSessionSwitch;

            // сторож памяти службы локскрина: она течёт на WMI-событиях процессов
            ServiceWatch.Start();

            _displayDebounce = new System.Windows.Forms.Timer { Interval = 1500 };
            _displayDebounce.Tick += (s, e) =>
            {
                _displayDebounce.Stop();
                EnsureLayout("после смены топологии");
                _iconTopologyAt = DateTime.Now;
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

            var p1 = new ToolStripMenuItem("Пресет 1 — только основной" + (Config.HotkeysEnabled && Config.HotkeyPreset1 ? "   (Ctrl+Shift+Num1)" : ""));
            p1.Click += (s, e) => ApplyPreset(1);
            menu.Items.Add(p1);

            var p2 = new ToolStripMenuItem("Пресет 2 — все мониторы" + (Config.HotkeysEnabled && Config.HotkeyPreset2 ? "   (Ctrl+Shift+Num2)" : ""));
            p2.Click += (s, e) => ApplyPreset(2);
            menu.Items.Add(p2);

            var cur = new ToolStripMenuItem("Запереть мышь на основном" + (Config.HotkeysEnabled && Config.HotkeyCursor ? "   (Ctrl+Shift+P)" : ""))
            {
                Checked = CursorLock != null && CursorLock.Active
            };
            cur.Click += (s, e) => ToggleCursorLock();
            menu.Items.Add(cur);

            var expl = new ToolStripMenuItem("Перезапустить Explorer" + (Config.HotkeysEnabled && Config.HotkeyExplorer ? "   (Ctrl+Shift+Num3)" : ""));
            expl.Click += (s, e) => RestartExplorer();
            menu.Items.Add(expl);

            var lockStubs = new ToolStripMenuItem("Заглушки на экране блокировки")
            {
                Checked = Config.LockStubsEnabled
            };
            lockStubs.Click += (s, e) => ToggleLockStubs();
            menu.Items.Add(lockStubs);

            var monitorsOff = new ToolStripMenuItem("Погасить мониторы через 3 с" +
                (Config.HotkeysEnabled && Config.HotkeyMonitorOff ? "   (Ctrl+Shift+Num4)" : ""));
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

            var iconSave = new ToolStripMenuItem("Запомнить раскладку иконок");
            iconSave.Click += (s, e) => SaveIconLayoutNow();
            menu.Items.Add(iconSave);

            var iconBack = new ToolStripMenuItem("Вернуть иконки на место" +
                (Config.HotkeysEnabled && Config.HotkeyIconsRestore ? "   (Ctrl+Shift+Num5)" : ""));
            iconBack.Click += (s, e) => RestoreIcons("из меню трея", true);
            menu.Items.Add(iconBack);

            var iconPrev = new ToolStripMenuItem("Вернуть предыдущую раскладку иконок");
            iconPrev.Click += (s, e) => RestorePreviousIcons();
            menu.Items.Add(iconPrev);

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
            // смена раскладки — главная причина «иконки уехали»: запоминаем, как было
            SaveIconLayoutQuiet("перед пресетом " + number);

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
            // Explorer вернёт иконки из своего кэша — если разрешение уже другое, они съедут
            SaveIconLayoutQuiet("перед перезапуском Explorer");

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
                            _iconTopologyAt = DateTime.Now;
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

            if (Config.HotkeysEnabled && Config.HotkeyCursor)
            {
                // буква — только она и живёт в RegisterHotKey
                Hotkeys.Register(HotkeyManager.ID_CURSOR, Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x50);   // P
                Hotkeys.Register(HotkeyManager.ID_CURSOR_ALT, Win32.MOD_CONTROL | Win32.MOD_ALT, 0x50);
            }

            // ЦИФРЫ — только нумпад и только через KeyboardHook (скан-код не врёт).
            // Верхний ряд 1–4 ничего не делает: раньше он дублировал эти же действия.
            if (NumpadHook != null)
            {
                NumpadHook.Enabled = Config.HotkeysEnabled;
                NumpadHook.SetActiveDigits(ActiveNumpadDigits());
            }
        }

        /// <summary>Какие цифры нумпада сейчас обслуживаем; остальные проходят мимо хука.</summary>
        private static int[] ActiveNumpadDigits()
        {
            var list = new List<int>();
            if (Config.HotkeyPreset1) list.Add(1);
            if (Config.HotkeyPreset2) list.Add(2);
            if (Config.HotkeyExplorer) list.Add(3);
            if (Config.HotkeyMonitorOff) list.Add(4);
            if (Config.HotkeyIconsRestore) list.Add(5);
            return list.ToArray();
        }

        private static void OnHotkey(int id)
        {
            switch (id)
            {
                case HotkeyManager.ID_CURSOR:
                case HotkeyManager.ID_CURSOR_ALT: ToggleCursorLock(); break;
                default: Log.Warn("Неизвестный хоткей id=" + id); break;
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
                _iconTopologyAt = DateTime.Now;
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
                _iconTopologyAt = DateTime.Now;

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
                ServiceWatch.OnUnlock();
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

        // ------------------------------------------------------------- иконки рабочего стола

        /// <summary>Сохранить раскладку иконок по кнопке (с уведомлением).</summary>
        internal static void SaveIconLayoutNow()
        {
            try
            {
                var cap = DesktopIcons.Capture();
                if (cap == null || cap.IsEmpty)
                {
                    Balloon("Не удалось прочитать иконки рабочего стола", ToolTipIcon.Warning);
                    return;
                }

                string why;
                if (!DesktopIcons.IsSane(cap, out why))
                {
                    Log.Warn("Иконки: не сохраняю раскладку — " + why);
                    Balloon("Раскладка не сохранена: " + why, ToolTipIcon.Warning);
                    return;
                }

                DesktopIcons.Save(cap);
                Icons = cap;
                Log.Info("Иконки: раскладка сохранена вручную (" + cap.Items.Count + " шт.)");
                Balloon("Раскладка иконок сохранена (" + cap.Items.Count + ")", ToolTipIcon.Info);
                if (Settings != null && Settings.Visible) Settings.ReloadAll();
            }
            catch (Exception ex) { Log.Error("SaveIconLayoutNow", ex); }
        }

        /// <summary>
        /// Тихое сохранение перед разрушительным действием (пресет, перезапуск Explorer).
        /// Если активен один монитор — не сохраняем: раскладка уже сжата Windows.
        /// </summary>
        internal static void SaveIconLayoutQuiet(string reason)
        {
            try
            {
                if (!Config.DesktopIconsEnabled) return;

                var cap = DesktopIcons.Capture();
                if (cap == null || cap.IsEmpty) return;

                string why;
                if (!DesktopIcons.IsSane(cap, out why))
                {
                    Log.Warn("Иконки: не запоминаю раскладку (" + reason + ") — " + why);
                    return;
                }

                DesktopIcons.Save(cap);
                Icons = cap;
                Log.Info("Иконки: раскладка запомнена (" + reason + ", " + cap.Items.Count + " шт.)");
            }
            catch (Exception ex) { Log.Error("SaveIconLayoutQuiet", ex); }
        }

        /// <summary>
        /// Слежка за иконками: если раскладка изменилась и постояла спокойно — запоминаем её
        /// автоматически. Работает по конфигурациям мониторов, поэтому чужие снимки не затирает.
        /// </summary>
        internal static void StartIconWatcher()
        {
            try
            {
                if (_iconWatch != null)
                {
                    if (!_iconWatch.Enabled && Config.IconsAutoSave) _iconWatch.Start();
                    return;
                }
                _iconWatch = new System.Windows.Forms.Timer { Interval = 2000 };
                _iconWatch.Tick += (s, e) => IconWatchTick();
                _iconWatch.Start();
                Log.Info("Иконки: слежка за раскладкой включена");
            }
            catch (Exception ex) { Log.Error("StartIconWatcher", ex); }
        }

        private static void IconWatchTick()
        {
            try
            {
                if (!Config.DesktopIconsEnabled || !Config.IconsAutoSave) return;

                // только что вернули раскладку или стол ещё перестраивается — не мешаем
                if ((DateTime.Now - _iconRestoreAt).TotalSeconds < 5) return;
                if ((DateTime.Now - _iconTopologyAt).TotalSeconds < 8) return;

                // иконку тащат мышью — подождём
                if ((Control.MouseButtons & MouseButtons.Left) != 0) return;

                var cap = DesktopIcons.Capture(true);
                if (cap == null || cap.IsEmpty) return;

                string why;
                if (!DesktopIcons.IsSane(cap, out why)) return;      // иконки за пределами стола
                if (HasStackedIcons(cap)) return;                     // свалены в кучу — не запоминаем

                string key = DesktopIcons.Fingerprint(cap);
                if (key != _iconWatchKey)
                {
                    // раскладка поменялась — ждём следующего замера, вдруг ещё тащат
                    _iconWatchKey = key;
                    _iconWatchStable = 0;
                    _iconWatchSaved = false;
                    return;
                }

                if (_iconWatchSaved) return;
                _iconWatchStable++;

                // такая же раскладка уже лежит в файле — зря не пишем
                var stored = DesktopIcons.Load();
                if (stored != null && DesktopIcons.Fingerprint(stored) == key)
                {
                    _iconWatchSaved = true;
                    return;
                }

                DesktopIcons.Save(cap);
                Icons = cap;
                _iconWatchSaved = true;
                Log.Info("Иконки: раскладка запомнена автоматически (" + cap.Items.Count + " шт.)");
            }
            catch (Exception ex) { Log.Error("IconWatchTick", ex); }
        }

        /// <summary>Две иконки в одной точке — признак того, что Windows сгребла их в кучу.</summary>
        private static bool HasStackedIcons(IconLayout layout)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var it in layout.Items)
                if (!seen.Add(it.X + "x" + it.Y)) return true;
            return false;
        }

        /// <summary>
        /// Вернуть сохранённую раскладку иконок.
        /// alwaysToast = true — действие руками (хоткей/меню/настройки), показываем плашку.
        /// alwaysToast = false — автовозврат (смена топологии, Explorer, сон, пресет): ТИХО, без уведомлений.
        /// </summary>
        internal static void RestoreIcons(string reason, bool alwaysToast = false)
        {
            try
            {
                if (!Config.DesktopIconsEnabled)
                {
                    if (alwaysToast) Toast.Show("Возврат иконок выключен в настройках", Theme.Orange);
                    return;
                }

                // берём раскладку именно под текущую конфигурацию мониторов
                Icons = DesktopIcons.Load();
                if (Icons == null || Icons.IsEmpty)
                {
                    Log.Info("Иконки: под эту конфигурацию мониторов раскладки нет (" + reason + ") — иконки не трогаю");
                    if (alwaysToast) Toast.Show("Под эту конфигурацию мониторов раскладка ещё не запомнена", Theme.Orange);
                    return;
                }

                int moved;
                string error;
                if (DesktopIcons.Apply(Icons, Config.IconsKeepOnPrimary, out moved, out error))
                {
                    _iconRestoreAt = DateTime.Now;
                    Log.Info("Иконки: раскладка возвращена (" + reason + "), переставлено " + moved);
                    if (alwaysToast)
                        Toast.Show(moved > 0 ? "Иконки возвращены на место" : "Иконки уже на своих местах",
                            moved > 0 ? Theme.Accent : Theme.Green);
                }
                else
                {
                    Log.Warn("Иконки: не удалось вернуть раскладку (" + reason + "): " + error);
                    if (alwaysToast) Toast.Show("Иконки: " + error, Theme.Orange);
                }

                if (Settings != null && Settings.Visible) Settings.ReloadAll();
            }
            catch (Exception ex) { Log.Error("RestoreIcons", ex); }
        }

        /// <summary>Вернуть раскладку, которая была до последнего «Запомнить» (файлы меняются местами).</summary>
        internal static void RestorePreviousIcons()
        {
            try
            {
                var prev = DesktopIcons.LoadPrevious();
                if (prev == null || prev.IsEmpty)
                {
                    Balloon("Предыдущей раскладки иконок нет", ToolTipIcon.Warning);
                    return;
                }

                int moved;
                string error;
                if (!DesktopIcons.Apply(prev, Config.IconsKeepOnPrimary, out moved, out error))
                {
                    Balloon("Не получилось: " + error, ToolTipIcon.Warning);
                    return;
                }

                // меняем файлы местами: текущая уйдёт в icons.prev.json
                DesktopIcons.Save(prev);
                Icons = prev;
                Log.Info("Иконки: возвращена предыдущая раскладка (" + prev.Items.Count + " шт., переставлено " + moved + ")");
                Balloon("Предыдущая раскладка возвращена", ToolTipIcon.Info);
                if (Settings != null && Settings.Visible) Settings.ReloadAll();
            }
            catch (Exception ex) { Log.Error("RestorePreviousIcons", ex); }
        }

        /// <summary>
        /// Проверка записи без последствий: снимаем раскладку и расставляем иконки ТЕМИ ЖЕ
        /// координатами (без клампа). Если после этого ничего не сдвинулось — запись работает.
        /// </summary>
        private static void IconsSelfTest()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                sb.AppendLine("listview=0x" + DesktopIcons.FindDesktopListView().ToInt64().ToString("X"));
                sb.AppendLine("autoarrange=" + DesktopIcons.AutoArrangeOn());

                var before = DesktopIcons.Capture();
                sb.AppendLine("before=" + (before == null ? "null" : before.Items.Count.ToString()));

                if (before != null && !before.IsEmpty)
                {
                    int moved;
                    string error;
                    bool ok = DesktopIcons.Apply(before, false, out moved, out error);
                    sb.AppendLine("apply=" + ok + " moved=" + moved + " err=" + error);

                    var after = DesktopIcons.Capture();
                    int diff = 0;
                    if (after != null)
                    {
                        var map = new Dictionary<string, IconPos>();
                        foreach (var it in after.Items) map[it.Name] = it;
                        foreach (var it in before.Items)
                        {
                            IconPos a;
                            if (!map.TryGetValue(it.Name, out a)) continue;
                            if (a.X != it.X || a.Y != it.Y)
                            {
                                diff++;
                                sb.AppendLine("  сдвиг: " + it.Name + " " + it.X + "," + it.Y + " -> " + a.X + "," + a.Y);
                            }
                        }
                    }
                    sb.AppendLine("after=" + (after == null ? "null" : after.Items.Count.ToString()) + " diff=" + diff);
                }
            }
            catch (Exception ex) { sb.AppendLine("EX " + ex); }

            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "dm-icons-test.txt"), sb.ToString(), System.Text.Encoding.UTF8); } catch { }
        }

        /// <summary>План без записи: что и куда переедет при включённом «только на основном».</summary>
        private static void IconsPlan()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                var cap = DesktopIcons.Capture();
                if (cap == null || cap.IsEmpty) { sb.AppendLine("раскладка не снята"); }
                else
                {
                    var report = new List<string>();
                    int moved;
                    string error;
                    bool ok = DesktopIcons.Apply(cap, true, out moved, out error, report, true);
                    sb.AppendLine("ok=" + ok + " err=" + error + " иконок=" + moved);
                    foreach (var line in report) sb.AppendLine("  " + line);
                }
            }
            catch (Exception ex) { sb.AppendLine("EX " + ex); }

            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "dm-icons-plan.txt"), sb.ToString(), System.Text.Encoding.UTF8); } catch { }
        }

        /// <summary>Диагностика: DisplayManager.exe --icons-dump → %TEMP%\dm-icons.txt</summary>
        private static void DumpIcons()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                IntPtr list = DesktopIcons.FindDesktopListView();
                sb.AppendLine("listview=0x" + list.ToInt64().ToString("X"));
                sb.AppendLine("autoarrange=" + DesktopIcons.AutoArrangeOn());
                sb.AppendLine("count=" + DesktopIcons.Count());
                sb.AppendLine("virtual=" + SystemInformation.VirtualScreen);
                sb.AppendLine("primary=" + Screen.PrimaryScreen.Bounds);

                // хранилище раскладок: что лежит и что выберется сейчас
                string sig = DesktopIcons.CurrentSignature();
                sb.AppendLine("signature=" + sig);
                var store = DesktopIcons.LoadStore();
                sb.AppendLine("layouts=" + store.Layouts.Count);
                foreach (var l in store.Layouts)
                    sb.AppendLine("  [" + l.SavedAt + "] " + l.Items.Count + " шт., prev " +
                        (l.PrevItems == null ? 0 : l.PrevItems.Count) + ", sig=" +
                        (l.Signature == "" ? "(старый формат)" : l.Signature));

                var pick = DesktopIcons.Load();
                sb.AppendLine("picked=" + (pick == null ? "нет — иконки не трогаем" :
                    pick.SavedAt + " (" + pick.Items.Count + " шт., " +
                    (pick.Signature == sig ? "точное совпадение" : "подходит по размеру") + ")"));
                if (pick != null)
                    sb.AppendLine("picked_fits=" + DesktopIcons.FitsDesktop(pick, SystemInformation.VirtualScreen));

                var cap = DesktopIcons.Capture();
                if (cap != null)
                {
                    sb.AppendLine("captured=" + cap.Items.Count);
                    foreach (var it in cap.Items) sb.AppendLine("  " + it.X + "," + it.Y + "  " + it.Name);
                }
            }
            catch (Exception ex) { sb.AppendLine("EX " + ex); }

            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "dm-icons.txt"), sb.ToString(), System.Text.Encoding.UTF8); } catch { }
        }

        /// <summary>Диагностика: DisplayManager.exe --ui-shot [путь.png] — отрисовать окно настроек в файл.</summary>
        private static void UiShot(string path)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Config = AppConfig.Load();

                var f = new SettingsForm();
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-6000, 0);
                f.ShowInTaskbar = false;
                f.Show();
                for (int i = 0; i < 30; i++) { Application.DoEvents(); Thread.Sleep(20); }

                using (var bmp = new Bitmap(f.ClientSize.Width, f.ClientSize.Height))
                {
                    // DrawToBitmap не зависит от DWM: рисует контролы напрямую, окно может быть за экраном
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                f.Close();
                Log.Info("UI-снимок сохранён: " + path);
            }
            catch (Exception ex) { Log.Error("UiShot", ex); }
        }

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);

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
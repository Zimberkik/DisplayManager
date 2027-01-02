using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DisplayManager
{
    /// <summary>
    /// Сторож памяти службы локскрина.
    ///
    /// Служба VoidVolker LogonService следит за появлением LogonUI.exe через WMI
    /// (Win32_ProcessStartTrace / Win32_ProcessStopTrace). Событие приходит на КАЖДЫЙ
    /// старт и останов любого процесса в системе, и на каждом служба оставляет
    /// неосвобождённый COM-объект. Замер на этой машине: ~600 КБ на событие, в простое
    /// ~7 МБ/с, на локскрине (свои UWP крутятся) ~32 МБ/с. Через какое-то время сборщик
    /// мусора всё-таки отпускает нативные блоки, поэтому память «сама» падает обратно
    /// к 300 МБ — но пик уже съел ОЗУ.
    ///
    /// Своего кода в службе у нас нет (чужой exe под LocalSystem), поэтому лечим
    /// единственным безопасным способом: перезапускаем её, когда память перевалила порог.
    ///
    /// Два режима:
    ///  * рабочая сессия — мягкий рестарт (sc stop/start), порог 800 МБ. Картинок там нет,
    ///    убивать нечего, рестарт невидим.
    ///  * локскрин — ЖЁСТКИЙ сброс (kill процесса + sc start), порог 1 ГБ. Мягкий нельзя:
    ///    его OnStop гасит Wallpaper.exe и картинки исчезнут до следующей блокировки.
    ///    При жёстком убийстве картинки остаются висеть (их рисуют отдельные процессы),
    ///    а новый экземпляр службы про локскрин не знает — сирот убираем при разблокировке.
    ///
    /// Тестовый режим: файл memwatch-test.flag рядом с exe опускает порог локскрина
    /// до 150 МБ (одно срабатывание, потом флаг удаляется сам).
    /// </summary>
    internal static class ServiceWatch
    {
        /// <summary>Имя процесса службы (то самое «Logon service» в диспетчере задач).</summary>
        private const string ProcName = "LogonService";

        /// <summary>Порог в рабочей сессии: выше — мягкий перезапуск.</summary>
        private const long LimitMb = 800;

        /// <summary>После разблокировки: память выше этого — сбрасываем сразу.</summary>
        private const long UnlockMb = 150;

        /// <summary>
        /// Порог на локскрине: выше — жёсткий сброс. Держим низко: главное — чтобы картинки
        /// были на месте, а раздувание службы под локскрином неважно. Пик в 1 ГБ вместо 4
        /// заодно оставляет запас ОЗУ, если локскрин затянется дольше защиты.
        /// </summary>
        private const long LockMb = 1000;

        /// <summary>Порог локскрина в тестовом режиме (флаг memwatch-test.flag).</summary>
        private const long LockTestMb = 150;

        /// <summary>
        /// Больше стольких Wallpaper.exe не накапливаем — жёсткий сброс пропускаем.
        /// Каждый жёсткий сброс оставляет +2 сироты (по одной на картинку), поэтому предел
        /// задаёт длительность защиты: с порогом 1 ГБ и паузой 180 с это ~9 сбросов ≈ 26 минут
        /// локскрина, ~1.3 ГБ в сиротах. Ниже 20 не опускать без пересчёта.
        /// </summary>
        private const int MaxWallpapers = 20;

        /// <summary>Как часто смотрим (мс).</summary>
        private const int Interval = 20000;

        /// <summary>Не чаще одного мягкого рестарта в столько секунд.</summary>
        private const int CooldownSeconds = 40;

        /// <summary>Не чаще одного жёсткого сброса в столько секунд (локскрин).</summary>
        private const int LockCooldownSeconds = 180;

        private static readonly string TestFlag =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "memwatch-test.flag");

        private static System.Windows.Forms.Timer _timer;
        private static bool _busy;
        private static DateTime _lastRestart = DateTime.MinValue;
        private static DateTime _lastLockKill = DateTime.MinValue;
        private static bool _orphanWarned;

        internal static void Start()
        {
            if (_timer != null) return;
            _timer = new System.Windows.Forms.Timer { Interval = Interval };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            Log.Info("Сторож службы локскрина включён (сессия " + LimitMb + " МБ, локскрин " +
                     LockMb + " МБ, предел сирот " + MaxWallpapers +
                     (File.Exists(TestFlag) ? ", ТЕСТОВЫЙ режим " + LockTestMb + " МБ" : "") + ")");
        }

        /// <summary>Память службы (сумма по всем экземплярам), МБ. -1 — служба не запущена.</summary>
        internal static long MemoryMb()
        {
            long total = 0;
            bool found = false;
            Process[] all = null;
            try
            {
                all = Process.GetProcessesByName(ProcName);
                foreach (var p in all)
                {
                    try
                    {
                        total += p.PrivateMemorySize64;
                        found = true;
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Log.Warn("Сторож службы: " + ex.Message); }
            finally
            {
                if (all != null)
                    foreach (var p in all) { try { p.Dispose(); } catch { } }
            }
            return found ? total / (1024 * 1024) : -1;
        }

        private static void Tick()
        {
            if (_busy) return;

            try
            {
                if (!LockStubs.Available) return;

                if (Program.SessionLocked) { LockTick(); return; }

                if ((DateTime.Now - _lastRestart).TotalSeconds < CooldownSeconds) return;

                long mb = MemoryMb();
                if (mb < 0 || mb < LimitMb) return;

                _busy = true;
                Task.Run(() =>
                {
                    try
                    {
                        // пока собирались — могли заблокировать сессию
                        if (Program.SessionLocked) return;
                        _lastRestart = DateTime.Now;
                        Log.Warn("Служба локскрина съела " + mb + " МБ (утечка в её WMI-слежке) — перезапускаю");
                        LockStubs.RestartService();
                        long after = MemoryMb();
                        Log.Info("Служба локскрина после перезапуска: " + (after < 0 ? "не запущена" : after + " МБ"));
                    }
                    catch (Exception ex) { Log.Error("Сторож службы: рестарт", ex); }
                    finally { _busy = false; }
                });
            }
            catch (Exception ex) { Log.Warn("Сторож службы: " + ex.Message); }
        }

        /// <summary>
        /// Локскрин: память растёт в разы быстрее, но мягкий рестарт тут запрещён —
        /// он погасит картинки. Поэтому жёсткий kill + sc start, картинки остаются.
        /// </summary>
        private static void LockTick()
        {
            bool test = File.Exists(TestFlag);
            long limit = test ? LockTestMb : LockMb;
            int cooldown = test ? 120 : LockCooldownSeconds;

            if ((DateTime.Now - _lastLockKill).TotalSeconds < cooldown) return;

            long mb = MemoryMb();
            if (mb < 0 || mb < limit) return;

            int walls = LockStubs.WallpaperCount();
            if (walls >= MaxWallpapers)
            {
                if (!_orphanWarned)
                {
                    _orphanWarned = true;
                    Log.Warn("Локскрин: служба на " + mb + " МБ, но картинок уже " + walls +
                             " — жёсткий сброс пропускаю, чтобы не плодить сирот");
                }
                return;
            }

            _busy = true;
            Task.Run(() =>
            {
                try
                {
                    if (!Program.SessionLocked) return;
                    _lastLockKill = DateTime.Now;
                    Log.Warn("Локскрин: служба съела " + mb + " МБ — жёсткий сброс (картинки должны остаться)");

                    bool ok = LockStubs.HardRestartService();
                    long after = MemoryMb();
                    Log.Info("Локскрин: служба " + (ok ? "поднята" : "НЕ ПОДНЯЛАСЬ (" + LockStubs.ServiceState() + ")") +
                             ", память " + (after < 0 ? "процесса нет" : after + " МБ") +
                             ", картинок на экране: " + LockStubs.WallpaperCount());

                    if (test && File.Exists(TestFlag))
                    {
                        try
                        {
                            File.Delete(TestFlag);
                            Log.Warn("Тестовый режим: флаг снят, порог локскрина снова " + LockMb + " МБ");
                        }
                        catch (Exception ex) { Log.Warn("Тестовый флаг: " + ex.Message); }
                    }
                }
                catch (Exception ex) { Log.Error("Сторож службы: жёсткий сброс", ex); }
                finally { _busy = false; }
            });
        }

        /// <summary>
        /// Разблокировались: убираем сирот Wallpaper.exe (их рисовала убитая служба,
        /// на скрытом десктопе Winlogon они невидимы, но жрут память) и сбрасываем
        /// всё, что служба накопила за локскрин.
        /// </summary>
        internal static void OnUnlock()
        {
            try
            {
                if (!LockStubs.Available) return;

                Task.Run(() =>
                {
                    try
                    {
                        // даём локскрину закрыться, чтобы не погасить картинки на ещё видимом экране
                        Thread.Sleep(1500);
                        if (Program.SessionLocked) return;

                        if (CountProcs("LogonUI") == 0)
                        {
                            int n = LockStubs.KillWallpapers();
                            if (n > 0) Log.Info("Разблокировка: убрано сирот Wallpaper.exe: " + n);
                        }
                        else
                        {
                            Log.Warn("Разблокировка: LogonUI ещё жив — сирот не трогаю");
                        }

                        long mb = MemoryMb();
                        if (mb < 0 || mb < UnlockMb) return;

                        _lastRestart = DateTime.Now;
                        Log.Warn("Разблокировка: служба локскрина держала " + mb + " МБ — сбрасываю рестартом");
                        LockStubs.RestartService();
                        long after = MemoryMb();
                        Log.Info("Служба локскрина после сброса: " + (after < 0 ? "не запущена" : after + " МБ"));
                    }
                    catch (Exception ex) { Log.Error("Сторож службы: сброс после разблокировки", ex); }
                });
            }
            catch (Exception ex) { Log.Warn("Сторож службы: " + ex.Message); }
        }

        private static int CountProcs(string name)
        {
            try
            {
                var all = Process.GetProcessesByName(name);
                int n = all.Length;
                foreach (var p in all) { try { p.Dispose(); } catch { } }
                return n;
            }
            catch { return -1; }
        }
    }
}

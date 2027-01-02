using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DisplayManager
{
    /// <summary>
    /// Заглушки на экране блокировки.
    ///
    /// Рисовать на защищённом рабочем столе Winlogon обычное приложение не может,
    /// поэтому мы НЕ рисуем сами — мы кормим уже установленную службу VoidVolker LogonService
    /// (LocalSystem + Wallpaper.exe на десктопе Winlogon) нашими картинками и координатами.
    ///
    /// ГЛАВНОЕ ПРАВИЛО (жизненно важное):
    /// ни одна запись в конфиге службы не должна пересекаться с прямоугольником основного
    /// монитора. Иначе картинка накроет поле ввода пароля и в систему не войти.
    /// Все проверки ниже — именно про это.
    /// </summary>
    internal static class LockStubs
    {
        internal const string DataRoot = @"C:\ProgramData\VoidVolker\LockScreen";
        internal const string ServiceExe = @"C:\Program Files\VoidVolker\LockScreen\LogonService\LogonService.exe";
        internal const string ServiceCfg = @"C:\Program Files\VoidVolker\LockScreen\LogonService\LogonService.exe.config";
        internal const string ServiceName = "LogonService";
        internal const string StubDir = DataRoot + @"\stubs";
        internal const string LogPath = DataRoot + @"\LogonService.log";

        /// <summary>Файл-рубильник: создал его — заглушки на локскрине выключаются при первой же синхронизации.</summary>
        internal const string PanicFlag = DataRoot + @"\no-stubs.flag";

        private static readonly object _gate = new object();
        private static string _lastStatus = "";

        internal static string LastStatus { get { return _lastStatus; } }

        internal static bool Available
        {
            get { return File.Exists(ServiceExe) && File.Exists(ServiceCfg); }
        }

        private sealed class StubEntry
        {
            public Rectangle Rect;
            public string File;
        }

        // ------------------------------------------------------------ публичное

        /// <summary>Пересобрать конфиг службы под текущую раскладку и текущие картинки.</summary>
        internal static string Sync()
        {
            lock (_gate)
            {
                try
                {
                    string s = SyncInternal();
                    if (s != _lastStatus)
                    {
                        Log.Info("Заглушки локскрина: " + s);
                        _lastStatus = s;
                    }
                    return s;
                }
                catch (Exception ex)
                {
                    Log.Error("Заглушки локскрина: синхронизация упала", ex);
                    return "ошибка: " + ex.Message;
                }
            }
        }

        /// <summary>Погасить все Wallpaper.exe (безопасно: они просто исчезнут с экрана).</summary>
        internal static int KillWallpapers()
        {
            EnableDebugPrivilege();
            int n = 0;
            try
            {
                foreach (var p in Process.GetProcessesByName("Wallpaper"))
                {
                    try { p.Kill(); n++; }
                    catch (Exception ex) { Log.Warn("Не удалось погасить Wallpaper.exe (" + p.Id + "): " + ex.Message); }
                    finally { p.Dispose(); }
                }
            }
            catch (Exception ex) { Log.Error("KillWallpapers", ex); }
            if (n > 0) Log.Warn("Погашено Wallpaper.exe: " + n);
            return n;
        }

        /// <summary>Отпечаток текущей раскладки — чтобы заметить смену топологии на локскрине.</summary>
        internal static string LayoutSignature()
        {
            try
            {
                var monitors = DisplayService.GetActiveMonitors();
                var primary = DisplayService.FindPrimary(monitors);
                var sb = new StringBuilder();
                sb.Append(primary == null
                    ? "P?"
                    : "P" + primary.Key + "@" + primary.X + "," + primary.Y + " " + primary.Width + "x" + primary.Height);
                foreach (var m in monitors)
                {
                    if (m.IsPrimary) continue;
                    sb.Append("|" + m.Key + "@" + m.X + "," + m.Y + " " + m.Width + "x" + m.Height);
                }
                return sb.ToString();
            }
            catch (Exception ex)
            {
                Log.Error("LayoutSignature", ex);
                return "?";
            }
        }

        internal static string ServiceState()
        {
            return QueryState();
        }

        /// <summary>Поднять службу, если она стоит (иначе на локскрине вообще ничего не будет).</summary>
        internal static void EnsureRunning()
        {
            if (!Available) return;
            string st = QueryState();
            if (st == "RUNNING" || st == "START_PENDING") return;
            Log.Warn("Служба локскрина в состоянии " + st + " — поднимаю");
            RunSc("start " + ServiceName);
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(250);
                if (QueryState() == "RUNNING") return;
            }
            Log.Error("Служба локскрина не поднялась (" + QueryState() + ")", null);
        }

        // ------------------------------------------------------------ внутренности

        private static string SyncInternal()
        {
            if (!Available) return "служба VoidVolker LockScreen не установлена";

            // пока мониторы погашены, CCD-вызовы могут разбудить экран и дёрнуть топологию
            if (Program.ScreenOff != null && Program.ScreenOff.Active)
            {
                Log.Info("Заглушки локскрина: экран погашен — Sync отложен");
                return "экран погашен — Sync отложен";
            }

            var monitors = DisplayService.GetActiveMonitors();
            var primary = DisplayService.FindPrimary(monitors);
            if (primary == null) return "не найден основной монитор — ничего не трогаю";

            // ПРЕДОХРАНИТЕЛЬ: при погашенных/переподключающихся мониторах топология
            // неполная (например, остался один дисплей 1024x600) — такой конфиг службы
            // сломает заглушки на локскрине. Лучше оставить прошлый рабочий конфиг.
            if (monitors.Count < 2)
            {
                Log.Warn("Заглушки локскрина: активных мониторов " + monitors.Count + " — топология неполная, конфиг не трогаю");
                return "топология неполная (" + monitors.Count + " монитор) — конфиг не трогаю";
            }

            var primaryRect = new Rectangle(primary.X, primary.Y, primary.Width, primary.Height);
            WritePrimaryRect(primaryRect);
            var entries = new List<StubEntry>();

            bool enabled = Program.Config.LockStubsEnabled;
            bool panic = File.Exists(PanicFlag);

            // снимок картинок: словарь могут править из UI-потока, а мы работаем в фоне
            var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var kv in Program.Config.OverlayImages) images[kv.Key] = kv.Value;
            }
            catch (Exception ex) { Log.Warn("Заглушки локскрина: не удалось прочитать OverlayImages: " + ex.Message); }

            if (enabled && !panic)
            {
                try { Directory.CreateDirectory(StubDir); }
                catch (Exception ex) { return "не удалось создать " + StubDir + ": " + ex.Message; }

                foreach (var m in monitors)
                {
                    if (m.IsPrimary) continue;

                    var rect = new Rectangle(m.X, m.Y, m.Width, m.Height);

                    // --- ПРЕДОХРАНИТЕЛЬ 1: основной монитор ---
                    if (rect == primaryRect)
                    {
                        Log.Warn("Заглушка локскрина: " + m.Title + " совпадает с основным — пропуск");
                        continue;
                    }
                    if (rect.IntersectsWith(primaryRect))
                    {
                        Log.Warn("Заглушка локскрина: " + m.Title + " (" + m.Geometry + ") пересекает основной — пропуск");
                        continue;
                    }
                    if (rect.Width < 2 || rect.Height < 2) continue;

                    string src;
                    if (!images.TryGetValue(m.Key, out src)) continue;
                    if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;

                    string file = PrepareImage(m.Key, src, rect.Width, rect.Height);
                    if (file == null) continue;

                    entries.Add(new StubEntry { Rect = rect, File = file });
                }
            }

            string text = BuildConfig(entries);
            bool changed = WriteIfChanged(text);

            if (panic) return "выключено рубильником no-stubs.flag (" + entries.Count + " записей)";

            EnsureRunning();
            if (changed) RestartService();

            string what = enabled ? "записей в конфиге службы" : "выключено в настройках";
            return what + ": " + entries.Count + Describe(entries);
        }

        private static string Describe(List<StubEntry> entries)
        {
            if (entries.Count == 0) return "";
            var sb = new StringBuilder(" [");
            for (int i = 0; i < entries.Count; i++)
            {
                if (i > 0) sb.Append("; ");
                sb.Append(entries[i].Rect.X).Append(",").Append(entries[i].Rect.Y)
                  .Append(" ").Append(entries[i].Rect.Width).Append("x").Append(entries[i].Rect.Height);
            }
            sb.Append("]");
            return sb.ToString();
        }

        /// <summary>
        /// Wallpaper.exe рисует картинку в натуральную величину по центру монитора,
        /// поэтому файл должен быть ровно размером с монитор. Режем «cover» и сохраняем JPEG.
        /// </summary>
        private static string PrepareImage(string key, string src, int w, int h)
        {
            try
            {
                string dst = Path.Combine(StubDir, Hash(key) + "_" + w + "x" + h + ".jpg");
                var srcInfo = new FileInfo(src);

                if (File.Exists(dst))
                {
                    var dstInfo = new FileInfo(dst);
                    if (dstInfo.Length > 1024 && dstInfo.LastWriteTimeUtc >= srcInfo.LastWriteTimeUtc) return dst;
                }

                using (var img = Image.FromFile(src))
                using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.SmoothingMode = SmoothingMode.HighQuality;

                        float s = Math.Max(w / (float)img.Width, h / (float)img.Height);
                        int dw = (int)Math.Ceiling(img.Width * s);
                        int dh = (int)Math.Ceiling(img.Height * s);
                        g.DrawImage(img, new Rectangle((w - dw) / 2, (h - dh) / 2, dw, dh));
                    }

                    var codec = JpegCodec();
                    if (codec == null) { bmp.Save(dst, ImageFormat.Jpeg); }
                    else
                    {
                        using (var ps = new EncoderParameters(1))
                        {
                            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                            bmp.Save(dst, codec, ps);
                        }
                    }
                }

                Log.Info("Заглушка локскрина: подготовлено " + Path.GetFileName(dst) + " (" + w + "x" + h + ")");
                return dst;
            }
            catch (Exception ex)
            {
                Log.Error("Заглушка локскрина: не удалось подготовить картинку " + src, ex);
                return null;
            }
        }

        private static ImageCodecInfo JpegCodec()
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }

        private static string Hash(string s)
        {
            using (var sha = SHA1.Create())
            {
                byte[] b = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                var sb = new StringBuilder();
                for (int i = 0; i < 6; i++) sb.Append(b[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string BuildConfig(List<StubEntry> entries)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            sb.AppendLine("<configuration>");
            sb.AppendLine("    <startup>");
            sb.AppendLine("        <supportedRuntime version=\"v4.0\"");
            sb.AppendLine("                          sku=\".NETFramework,Version=v4.8.1\" />");
            sb.AppendLine("    </startup>");
            sb.AppendLine("    <appSettings>");
            sb.AppendLine("        <!-- Заглушки DisplayManager. Формат: x y w h файл. Основной монитор не трогаем никогда. -->");

            for (int i = 0; i < entries.Count; i++)
            {
                string k = "Stub" + i;
                var r = entries[i].Rect;
                sb.AppendLine("        <add key=\"App " + k + "\" value=\"../Wallpaper.exe\" />");
                sb.AppendLine("        <add key=\"App.Arguments " + k + "\" value=\"" +
                              r.X + " " + r.Y + " " + r.Width + " " + r.Height + " " + Xml(entries[i].File) + "\" />");
                sb.AppendLine("        <add key=\"App.Restart " + k + "\" value=\"true\" />");
                sb.AppendLine("        <add key=\"App.RestartLimit " + k + "\" value=\"10\" />");
            }

            sb.AppendLine("        <add key=\"LogEnabled\" value=\"true\" />");
            sb.AppendLine("        <add key=\"LogPath\" value=\"" + Xml(LogPath) + "\" />");
            sb.AppendLine("        <add key=\"Description\" value=\"Logon Service for running applications on logon screen\" />");
            sb.AppendLine("        <add key=\"DisplayName\" value=\"Logon Service\" />");
            sb.AppendLine("        <add key=\"ServiceName\" value=\"LogonService\" />");
            sb.AppendLine("    </appSettings>");
            sb.AppendLine("</configuration>");
            return sb.ToString();
        }

        private static string Xml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        private static bool WriteIfChanged(string text)
        {
            try
            {
                string old = File.Exists(ServiceCfg) ? File.ReadAllText(ServiceCfg) : "";
                if (Norm(old) == Norm(text)) return false;

                try { File.Copy(ServiceCfg, ServiceCfg + ".dm.bak", true); } catch { }
                File.WriteAllText(ServiceCfg, text, new UTF8Encoding(true));
                Log.Info("Заглушки локскрина: конфиг службы обновлён");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Заглушки локскрина: не удалось записать конфиг службы", ex);
                return false;
            }
        }

        private static string Norm(string s)
        {
            return (s ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        }

        /// <summary>
        /// Перезапустить службу. Вызывается и из Sync (уже под _gate — lock реентрантный),
        /// и из сторожа памяти, поэтому блокировка внутри.
        /// </summary>
        internal static void RestartService()
        {
            lock (_gate) RestartServiceLocked();
        }

        private static void RestartServiceLocked()
        {
            RunSc("stop " + ServiceName);
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(250);
                string st = QueryState();
                if (st == "STOPPED") break;
            }
            RunSc("start " + ServiceName);
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(250);
                if (QueryState() == "RUNNING") { Log.Info("Служба локскрина перезапущена"); return; }
            }
            Log.Error("Служба локскрина не перезапустилась (" + QueryState() + ")", null);
        }

        /// <summary>
        /// Жёсткий перезапуск: убиваем процессы службы МИНУЯ её OnStop (который гасит
        /// Wallpaper.exe) и поднимаем заново. Картинки на локскрине остаются висеть —
        /// их рисуют отдельные процессы, которые переживают смерть службы.
        /// Новый экземпляр про локскрин не знает (он реагирует только на старт LogonUI.exe),
        /// поэтому сирот Wallpaper.exe убираем сами при разблокировке.
        /// </summary>
        internal static bool HardRestartService()
        {
            lock (_gate)
            {
                EnableDebugPrivilege();

                try
                {
                    foreach (var p in Process.GetProcessesByName(ServiceName))
                    {
                        try { p.Kill(); Log.Warn("Убит процесс службы, PID " + p.Id); }
                        catch (Exception ex) { Log.Warn("Не удалось убить " + ServiceName + " (" + p.Id + "): " + ex.Message); }
                        finally { p.Dispose(); }
                    }
                }
                catch (Exception ex) { Log.Error("HardRestartService: kill", ex); }

                // ждём, пока процессы реально исчезнут
                for (int i = 0; i < 40; i++)
                {
                    if (CountProcs(ServiceName) == 0) break;
                    Thread.Sleep(200);
                }

                // поднимаем (sc start может ответить ошибкой, хотя служба уже стартует — проверяем состояние)
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    RunSc("start " + ServiceName);
                    for (int i = 0; i < 40; i++)
                    {
                        Thread.Sleep(250);
                        if (QueryState() == "RUNNING") return true;
                    }
                    Thread.Sleep(1000);
                }

                Log.Error("Служба локскрина не поднялась после жёсткого убийства (" + QueryState() + ")", null);
                return false;
            }
        }

        /// <summary>Сколько процессов службы сейчас живо (0 — служба лежит).</summary>
        internal static int ServiceProcCount()
        {
            return CountProcs(ServiceName);
        }

        /// <summary>Сколько Wallpaper.exe рисует сейчас (свои + сироты).</summary>
        internal static int WallpaperCount()
        {
            return CountProcs("Wallpaper");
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

        private static string QueryState()
        {
            try
            {
                string outp = RunSc("query " + ServiceName);
                foreach (var line in outp.Split('\n'))
                {
                    string t = line.Trim();
                    if (!t.StartsWith("STATE", StringComparison.OrdinalIgnoreCase)) continue;
                    var parts = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4) return parts[3].ToUpperInvariant();
                }
            }
            catch (Exception ex) { Log.Error("sc query " + ServiceName, ex); }
            return "UNKNOWN";
        }

        private static string RunSc(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("sc.exe", args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    return string.IsNullOrEmpty(o) ? e : o;
                }
            }
            catch (Exception ex)
            {
                Log.Error("sc " + args, ex);
                return "";
            }
        }

        // ------------------------------------------------------------ сторож

        /// <summary>
        /// Аварийный сторож (--lockguard, запускается задачей от SYSTEM).
        /// Читает готовый конфиг службы и выкидывает любую запись, которая пересекается
        /// с прямоугольником основного монитора. Нужен на случай, если конфиг когда-нибудь
        /// окажется кривым: тогда картинка исчезнет сама и в систему можно будет войти.
        /// </summary>
        internal static void GuardRun()
        {
            try
            {
                if (!Available) return;

                var primary = ReadPrimaryRect();
                if (primary == null)
                {
                    Log.Warn("Сторож локскрина: нет primary-rect.txt — ничего не трогаю");
                    return;
                }

                var keep = new List<StubEntry>();
                if (!File.Exists(PanicFlag) && File.Exists(ServiceCfg))
                {
                    var doc = new System.Xml.XmlDocument();
                    doc.Load(ServiceCfg);
                    var nodes = doc.SelectNodes("/configuration/appSettings/add");
                    if (nodes != null)
                    {
                        foreach (System.Xml.XmlNode n in nodes)
                        {
                            if (n.Attributes == null) continue;
                            var keyAttr = n.Attributes["key"];
                            if (keyAttr == null) continue;
                            if (!keyAttr.Value.StartsWith("App.Arguments ", StringComparison.OrdinalIgnoreCase)) continue;

                            var valAttr = n.Attributes["value"];
                            var e = ParseEntry(valAttr == null ? "" : valAttr.Value);
                            if (e == null) continue;

                            if (e.Rect.IntersectsWith(primary.Value))
                            {
                                Log.Warn("Сторож локскрина: выкидываю запись поверх основного: " + e.Rect.X + "," + e.Rect.Y +
                                         " " + e.Rect.Width + "x" + e.Rect.Height);
                                continue;
                            }
                            keep.Add(e);
                        }
                    }
                }

                if (WriteIfChanged(BuildConfig(keep)))
                {
                    Log.Warn("Сторож локскрина: конфиг службы почищен, перезапускаю службу");
                    RestartService();
                }
            }
            catch (Exception ex) { Log.Error("Сторож локскрина", ex); }
        }

        private static StubEntry ParseEntry(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return null;
            var nums = new int[4];
            string rest = val;
            for (int k = 0; k < 4; k++)
            {
                rest = rest.TrimStart();
                int sp = rest.IndexOf(' ');
                if (sp <= 0) return null;
                int v;
                if (!int.TryParse(rest.Substring(0, sp), out v)) return null;
                nums[k] = v;
                rest = rest.Substring(sp + 1);
            }
            rest = rest.Trim();
            if (rest.Length == 0) return null;
            return new StubEntry { Rect = new Rectangle(nums[0], nums[1], nums[2], nums[3]), File = rest };
        }

        private static Rectangle? ReadPrimaryRect()
        {
            try
            {
                string f = Path.Combine(DataRoot, "primary-rect.txt");
                if (!File.Exists(f)) return null;
                var p = File.ReadAllText(f).Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 4) return null;
                return new Rectangle(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
            }
            catch { return null; }
        }

        private static void WritePrimaryRect(Rectangle r)
        {
            try
            {
                Directory.CreateDirectory(DataRoot);
                File.WriteAllText(Path.Combine(DataRoot, "primary-rect.txt"), r.X + " " + r.Y + " " + r.Width + " " + r.Height);
            }
            catch (Exception ex) { Log.Warn("primary-rect.txt: " + ex.Message); }
        }

        // ------------------------------------------------------------ привилегии

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr h, uint acc, out IntPtr token);

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string host, string name, out long luid);

        [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokPrivNew state,
            int len, IntPtr prev, IntPtr retLen);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct TokPrivNew
        {
            public int Count;
            public long Luid;
            public int Attr;
        }

        private static bool _debugPriv;

        /// <summary>Чтобы погасить Wallpaper.exe (процесс SYSTEM), нужен SeDebugPrivilege.</summary>
        private static void EnableDebugPrivilege()
        {
            if (_debugPriv) return;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008, out token)) return;
                long luid;
                if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out luid)) return;
                var tp = new TokPrivNew { Count = 1, Luid = luid, Attr = 0x00000002 };
                if (AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) _debugPriv = true;
            }
            catch (Exception ex) { Log.Warn("SeDebugPrivilege: " + ex.Message); }
        }
    }
}

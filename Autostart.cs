using System;
using System.Diagnostics;
using System.IO;

namespace DisplayManager
{
    /// <summary>Автозапуск через Планировщик задач (мгновенно при входе, с повышенными правами если разрешат).</summary>
    internal static class Autostart
    {
        private const string TaskName = "DisplayManager";

        public static bool IsEnabled()
        {
            try
            {
                var r = Run("schtasks.exe", "/Query /TN \"" + TaskName + "\"");
                return r.exit == 0;
            }
            catch (Exception ex)
            {
                Log.Error("Autostart.IsEnabled", ex);
                return false;
            }
        }

        /// <summary>Путь к exe, который прописан в задаче (или null).</summary>
        public static string CurrentTarget()
        {
            try
            {
                var r = Run("schtasks.exe", "/Query /TN \"" + TaskName + "\" /XML");
                if (r.exit != 0) return null;

                int a = r.output.IndexOf("<Command>", StringComparison.OrdinalIgnoreCase);
                if (a < 0) return null;
                a += "<Command>".Length;
                int b = r.output.IndexOf("</Command>", a, StringComparison.OrdinalIgnoreCase);
                if (b < 0) return null;
                return r.output.Substring(a, b - a).Trim();
            }
            catch { return null; }
        }

        public static bool Enable(out string message)
        {
            try
            {
                string exe = Environment.ProcessPath ?? "";
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    message = "не удалось определить путь к exe";
                    return false;
                }

                string tr = "\"" + exe + "\"";

                // 1) с повышенными правами
                var r1 = Run("schtasks.exe",
                    "/Create /TN \"" + TaskName + "\" /TR " + tr + " /SC ONLOGON /RL HIGHEST /F /DELAY 0000:00");
                if (r1.exit == 0)
                {
                    message = "автозапуск включён (повышенные права)";
                    Log.Info("Автозапуск: " + message + " -> " + exe);
                    return true;
                }

                // 2) обычные права
                var r2 = Run("schtasks.exe",
                    "/Create /TN \"" + TaskName + "\" /TR " + tr + " /SC ONLOGON /RL LIMITED /F /DELAY 0000:00");
                if (r2.exit == 0)
                {
                    message = "автозапуск включён (обычные права)";
                    Log.Warn("Автозапуск без повышения прав. Причина: " + Clean(r1.output + r1.err));
                    return true;
                }

                message = "не удалось: " + Clean(r2.output + r2.err);
                Log.Error("Автозапуск не создан: " + message);
                return false;
            }
            catch (Exception ex)
            {
                message = "ошибка: " + ex.Message;
                Log.Error("Autostart.Enable", ex);
                return false;
            }
        }

        public static bool Disable(out string message)
        {
            try
            {
                var r = Run("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F");
                if (r.exit == 0) { message = "автозапуск выключен"; return true; }
                message = "не удалось: " + Clean(r.output + r.err);
                return false;
            }
            catch (Exception ex)
            {
                message = "ошибка: " + ex.Message;
                Log.Error("Autostart.Disable", ex);
                return false;
            }
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "нет вывода";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length > 160 ? s.Substring(0, 160) : s;
        }

        private static (int exit, string output, string err) Run(string file, string args)
        {
            // ВАЖНО: рабочая папка = TEMP. С папкой самого exe CreateProcess
            // на этой машине возвращает ACCESS_DENIED (проверено эмпирически).
            string workDir = Path.GetTempPath();

            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = workDir
                };

                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(20000))
                    {
                        try { p.Kill(); } catch { }
                        return (-1, o, "таймаут");
                    }
                    return (p.ExitCode, o, e);
                }
            }
            catch (Exception ex)
            {
                // ВАЖНО: /RL HIGHEST без прав админа валит сам запуск процесса —
                // исключение не должно вылетать наружу, иначе не сработает фолбэк на LIMITED
                return (-1, "", ex.Message);
            }
        }
    }
}

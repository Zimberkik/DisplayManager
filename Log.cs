using System;
using System.IO;
using System.Text;

namespace DisplayManager
{
    /// <summary>Простое логирование в файл с ротацией (не даёт файлу разрастаться).</summary>
    internal static class Log
    {
        private static readonly object _lock = new object();
        private const long MaxBytes = 1024 * 1024; // 1 МБ
        private const int MaxFiles = 3;
        private static string _path;

        public static string FilePath
        {
            get
            {
                if (_path == null) _path = ResolvePath();
                return _path;
            }
        }

        private static string ResolvePath()
        {
            string dir = AppPaths.ExeDir;
            try
            {
                string p = Path.Combine(dir, "DisplayManager.log");
                using (var fs = new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                return p;
            }
            catch
            {
                return Path.Combine(AppPaths.DataDir, "DisplayManager.log");
            }
        }

        public static void Info(string msg) { Write("INFO ", msg); }
        public static void Warn(string msg) { Write("WARN ", msg); }
        public static void Error(string msg) { Write("ERROR", msg); }

        public static void Error(string msg, Exception ex)
        {
            Write("ERROR", msg + " :: " + (ex == null ? "" : ex.GetType().Name + ": " + ex.Message));
        }

        private static void Write(string level, string msg)
        {
            try
            {
                lock (_lock)
                {
                    string file = FilePath;
                    Rotate(file);
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + msg + Environment.NewLine;
                    File.AppendAllText(file, line, Encoding.UTF8);
                }
            }
            catch { /* логирование не должно ронять приложение */ }
        }

        private static void Rotate(string file)
        {
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists || fi.Length < MaxBytes) return;

                for (int i = MaxFiles - 1; i >= 1; i--)
                {
                    string older = file + "." + i;
                    string newer = file + "." + (i + 1);
                    if (File.Exists(older))
                    {
                        if (File.Exists(newer)) File.Delete(newer);
                        File.Move(older, newer);
                    }
                }
                string first = file + ".1";
                if (File.Exists(first)) File.Delete(first);
                File.Move(file, first);
            }
            catch { }
        }
    }

    /// <summary>Пути приложения.</summary>
    internal static class AppPaths
    {
        public static string ExeDir
        {
            get { return AppContext.BaseDirectory.TrimEnd('\\'); }
        }

        public static string DataDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZimSoft", "DisplayManager");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string ConfigFile { get { return Path.Combine(DataDir, "config.json"); } }
    }
}

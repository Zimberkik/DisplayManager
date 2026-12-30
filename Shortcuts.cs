using System;
using System.IO;

namespace DisplayManager
{
    /// <summary>Ярлыки на рабочем столе и в меню «Пуск» (через WScript.Shell).</summary>
    internal static class Shortcuts
    {
        public static string DesktopDir
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        public static string StartMenuDir
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); }
        }

        public static bool CreateDesktop(string exePath, out string lnkPath)
        {
            lnkPath = Path.Combine(DesktopDir, "DisplayManager.lnk");
            return Create(lnkPath, exePath);
        }

        public static bool CreateStartMenu(string exePath, out string lnkPath)
        {
            lnkPath = Path.Combine(StartMenuDir, "DisplayManager.lnk");
            return Create(lnkPath, exePath);
        }

        public static bool Create(string lnkPath, string exePath)
        {
            try
            {
                string dir = Path.GetDirectoryName(exePath) ?? "";
                var t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) { Log.Warn("WScript.Shell недоступен"); return false; }

                dynamic shell = Activator.CreateInstance(t);
                dynamic lnk = shell.CreateShortcut(lnkPath);
                lnk.TargetPath = exePath;
                lnk.WorkingDirectory = dir;
                lnk.IconLocation = exePath + ",0";
                lnk.Description = "DisplayManager — топология мониторов и пресеты";
                lnk.WindowStyle = 1;
                lnk.Save();
                Log.Info("Ярлык создан: " + lnkPath);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Не удалось создать ярлык " + lnkPath, ex);
                return false;
            }
        }
    }
}

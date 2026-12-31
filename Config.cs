using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DisplayManager
{
    /// <summary>Снимок одного пути CCD (монитор + режим) для пресета.</summary>
    internal sealed class PathRec
    {
        /// <summary>Аппаратный ключ монитора (device path / EDID), а не порядковый номер.</summary>
        public string TargetKey { get; set; } = "";
        public string MonitorName { get; set; } = "";

        public uint TargetId { get; set; }
        public uint SourceId { get; set; }
        public int OutputTechnology { get; set; }
        public int Rotation { get; set; }
        public int Scaling { get; set; }
        public uint Flags { get; set; }

        public SourceModeRec Source { get; set; } = new SourceModeRec();
        public TargetModeRec Target { get; set; } = new TargetModeRec();
    }

    internal sealed class SourceModeRec
    {
        public uint Width { get; set; }
        public uint Height { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int PixelFormat { get; set; }
    }

    internal sealed class TargetModeRec
    {
        public ulong PixelRate { get; set; }
        public uint HSyncNum { get; set; }
        public uint HSyncDen { get; set; }
        public uint VSyncNum { get; set; }
        public uint VSyncDen { get; set; }
        public uint ActiveWidth { get; set; }
        public uint ActiveHeight { get; set; }
        public uint TotalWidth { get; set; }
        public uint TotalHeight { get; set; }
        public uint VideoStandard { get; set; }
        public int ScanLineOrdering { get; set; }
    }

    internal sealed class Preset
    {
        public string Name { get; set; } = "";
        public string SavedAt { get; set; } = "";
        public List<PathRec> Paths { get; set; } = new List<PathRec>();

        [JsonIgnore]
        public bool IsEmpty { get { return Paths == null || Paths.Count == 0; } }
    }

    internal sealed class AppConfig
    {
        // --- монитор-якорь ---
        public string MainTargetKey { get; set; } = "";
        public uint MainTargetId { get; set; }
        public string MainMonitorName { get; set; } = "";
        public bool EnforcePrimary { get; set; } = true;

        // --- горячие клавиши ---
        public bool HotkeysEnabled { get; set; } = true;
        public bool HotkeyPreset1 { get; set; } = true;
        public bool HotkeyPreset2 { get; set; } = true;
        public bool HotkeyCursor { get; set; } = true;
        public bool HotkeyExplorer { get; set; } = true;
        public bool HotkeyMonitorOff { get; set; } = true;
        public bool HotkeyIconsRestore { get; set; } = true;

        // --- пресеты ---
        public Preset Preset1 { get; set; } = new Preset { Name = "Только основной" };
        public Preset Preset2 { get; set; } = new Preset { Name = "Все мониторы" };

        // --- картинки на вторичных мониторах ---
        public bool OverlaysEnabled { get; set; } = true;

        /// <summary>Те же картинки показывать на экране блокировки (через службу VoidVolker LogonService).</summary>
        public bool LockStubsEnabled { get; set; } = true;
        public Dictionary<string, string> OverlayImages { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // --- иконки рабочего стола ---
        /// <summary>Возвращать иконки на место после смены мониторов и других событий.</summary>
        public bool DesktopIconsEnabled { get; set; } = true;

        /// <summary>Запоминать раскладку автоматически, когда иконки сдвинулись.</summary>
        public bool IconsAutoSave { get; set; } = true;

        /// <summary>Иконки, оказавшиеся не на основном мониторе, раскладывать по свободным клеткам основного.</summary>
        public bool IconsKeepOnPrimary { get; set; } = true;

        // --- прочее ---
        public bool CursorLockOnStartup { get; set; } = false;
        public bool ShowBalloonOnAction { get; set; } = true;

        [JsonIgnore]
        public static JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(AppPaths.ConfigFile))
                {
                    string json = File.ReadAllText(AppPaths.ConfigFile);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                    if (cfg != null)
                    {
                        if (cfg.OverlayImages == null) cfg.OverlayImages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (cfg.Preset1 == null) cfg.Preset1 = new Preset { Name = "Только основной" };
                        if (cfg.Preset2 == null) cfg.Preset2 = new Preset { Name = "Все мониторы" };
                        return cfg;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Не удалось прочитать config.json, беру настройки по умолчанию", ex);
            }
            return new AppConfig();
        }

        public void Save()
        {
            try
            {
                string json = JsonSerializer.Serialize(this, JsonOptions);
                string tmp = AppPaths.ConfigFile + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(AppPaths.ConfigFile)) File.Delete(AppPaths.ConfigFile);
                File.Move(tmp, AppPaths.ConfigFile);
            }
            catch (Exception ex)
            {
                Log.Error("Не удалось сохранить config.json", ex);
            }
        }
    }
}

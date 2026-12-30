using System;
using System.Collections.Generic;
using System.Linq;
using DisplayManager.Native;

namespace DisplayManager
{
    /// <summary>Активный монитор в текущей раскладке.</summary>
    internal sealed class MonitorInfo
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string DevicePath { get; set; } = "";
        public Ccd.LUID Adapter { get; set; }
        public uint TargetId { get; set; }
        public uint SourceId { get; set; }
        public string GdiName { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Rotation { get; set; }
        public int OutputTechnology { get; set; }
        public double Refresh { get; set; }
        public bool IsVirtual { get; set; }
        public bool IsPrimary { get; set; }

        public string Title
        {
            get
            {
                string n = string.IsNullOrWhiteSpace(Name) ? "Без имени" : Name;
                return n + (IsVirtual ? " (виртуальный)" : "");
            }
        }

        public string Geometry
        {
            get { return X + "," + Y + "  " + Width + "×" + Height + (Refresh > 0 ? "  @" + Refresh.ToString("0") + " Гц" : ""); }
        }
    }

    /// <summary>Вся логика CCD API: чтение раскладки, снимки, применение пресетов.</summary>
    internal static class DisplayService
    {
        public const int TECH_INDIRECT_WIRED = 15;
        public const int TECH_INDIRECT_VIRTUAL = 16;
        public const int TECH_MIRACAST = 17;

        public static bool IsVirtualTech(int tech)
        {
            return tech == TECH_INDIRECT_WIRED || tech == TECH_INDIRECT_VIRTUAL || tech == TECH_MIRACAST;
        }

        public static string BuildKey(Ccd.LUID adapter, uint targetId, string devicePath)
        {
            if (!string.IsNullOrWhiteSpace(devicePath)) return devicePath;
            return "T" + adapter.LowPart + ":" + targetId;
        }

        private static int ModeIndex(uint idx)
        {
            int i = (int)(idx & 0xFFFF);
            return i == 0xFFFF ? -1 : i;
        }

        // ---------------------------------------------------------------- чтение

        public static List<MonitorInfo> GetActiveMonitors()
        {
            var list = new List<MonitorInfo>();
            Ccd.PATH_INFO[] paths;
            Ccd.MODE_INFO[] modes;
            if (Ccd.Query(Ccd.QDC_ONLY_ACTIVE_PATHS, out paths, out modes) != 0) return list;

            foreach (var p in paths)
            {
                if ((p.flags & Ccd.DISPLAYCONFIG_PATH_ACTIVE) == 0) continue;

                int si = ModeIndex(p.sourceInfo.modeInfoIdx);
                if (si < 0 || si >= modes.Length) continue;
                if (modes[si].infoType != Ccd.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE) continue;

                var tn = Ccd.GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
                var sn = Ccd.GetSourceName(p.sourceInfo.adapterId, p.sourceInfo.id);
                var sm = modes[si].mode.sourceMode;

                var mi = new MonitorInfo
                {
                    Key = BuildKey(p.targetInfo.adapterId, p.targetInfo.id, tn.monitorDevicePath),
                    Name = tn.monitorFriendlyDeviceName ?? "",
                    DevicePath = tn.monitorDevicePath ?? "",
                    Adapter = p.targetInfo.adapterId,
                    TargetId = p.targetInfo.id,
                    SourceId = p.sourceInfo.id,
                    GdiName = sn.viewGdiDeviceName ?? "",
                    X = sm.position.x,
                    Y = sm.position.y,
                    Width = (int)sm.width,
                    Height = (int)sm.height,
                    Rotation = p.targetInfo.rotation,
                    OutputTechnology = p.targetInfo.outputTechnology,
                    IsVirtual = IsVirtualTech(p.targetInfo.outputTechnology),
                    Refresh = p.targetInfo.refreshRate.Denominator != 0
                        ? p.targetInfo.refreshRate.Numerator / (double)p.targetInfo.refreshRate.Denominator : 0
                };
                mi.IsPrimary = (mi.X == 0 && mi.Y == 0);
                list.Add(mi);
            }

            return list.OrderBy(m => m.X).ThenBy(m => m.Y).ToList();
        }

        /// <summary>Аппаратный ключ монитора, который сейчас стоит в (0,0).</summary>
        public static MonitorInfo FindPrimary(List<MonitorInfo> monitors)
        {
            return monitors.FirstOrDefault(m => m.X == 0 && m.Y == 0) ?? monitors.FirstOrDefault();
        }

        public static MonitorInfo FindByKey(List<MonitorInfo> monitors, string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            return monitors.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Кандидаты из QDC_ALL_PATHS: ключ монитора -> (адаптер, targetId, sourceId, доступен).</summary>
        private sealed class Candidate
        {
            public Ccd.LUID TargetAdapter;
            public Ccd.LUID SourceAdapter;
            public uint TargetId;
            public uint SourceId;
            public bool Available;
        }

        private static Dictionary<string, Candidate> GetCandidates()
        {
            var map = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
            Ccd.PATH_INFO[] paths;
            Ccd.MODE_INFO[] modes;
            if (Ccd.Query(Ccd.QDC_ALL_PATHS, out paths, out modes) != 0) return map;

            foreach (var p in paths)
            {
                if (p.targetInfo.targetAvailable == 0) continue;
                var tn = Ccd.GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
                string key = BuildKey(p.targetInfo.adapterId, p.targetInfo.id, tn.monitorDevicePath);
                if (string.IsNullOrEmpty(key)) continue;

                Candidate c;
                if (!map.TryGetValue(key, out c))
                {
                    c = new Candidate
                    {
                        TargetAdapter = p.targetInfo.adapterId,
                        SourceAdapter = p.sourceInfo.adapterId,
                        TargetId = p.targetInfo.id,
                        SourceId = p.sourceInfo.id,
                        Available = true
                    };
                    map[key] = c;
                }
                // предпочитаем путь, который сейчас активен
                if ((p.flags & Ccd.DISPLAYCONFIG_PATH_ACTIVE) != 0)
                {
                    c.SourceId = p.sourceInfo.id;
                    c.SourceAdapter = p.sourceInfo.adapterId;
                }
            }
            return map;
        }

        /// <summary>Сколько мониторов физически подключено (не обязательно включено).</summary>
        public static int CountConnected()
        {
            try { return GetCandidates().Count; }
            catch (Exception ex) { Log.Error("CountConnected", ex); return 0; }
        }

        // ---------------------------------------------------------------- снимок

        public static Preset CaptureSnapshot(string name)
        {
            var preset = new Preset { Name = name, SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };

            Ccd.PATH_INFO[] paths;
            Ccd.MODE_INFO[] modes;
            if (Ccd.Query(Ccd.QDC_ONLY_ACTIVE_PATHS, out paths, out modes) != 0)
            {
                Log.Error("CaptureSnapshot: QueryDisplayConfig не удался");
                return preset;
            }

            foreach (var p in paths)
            {
                if ((p.flags & Ccd.DISPLAYCONFIG_PATH_ACTIVE) == 0) continue;

                int si = ModeIndex(p.sourceInfo.modeInfoIdx);
                int ti = ModeIndex(p.targetInfo.modeInfoIdx);
                if (si < 0 || si >= modes.Length) continue;

                var tn = Ccd.GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
                var sm = modes[si].mode.sourceMode;

                var rec = new PathRec
                {
                    TargetKey = BuildKey(p.targetInfo.adapterId, p.targetInfo.id, tn.monitorDevicePath),
                    MonitorName = tn.monitorFriendlyDeviceName ?? "",
                    TargetId = p.targetInfo.id,
                    SourceId = p.sourceInfo.id,
                    OutputTechnology = p.targetInfo.outputTechnology,
                    Rotation = p.targetInfo.rotation,
                    Scaling = p.targetInfo.scaling,
                    Flags = p.flags,
                    Source = new SourceModeRec
                    {
                        Width = sm.width,
                        Height = sm.height,
                        X = sm.position.x,
                        Y = sm.position.y,
                        PixelFormat = sm.pixelFormat
                    }
                };

                if (ti >= 0 && ti < modes.Length && modes[ti].infoType == Ccd.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                {
                    var tm = modes[ti].mode.targetMode;
                    rec.Target = new TargetModeRec
                    {
                        PixelRate = tm.pixelRate,
                        HSyncNum = tm.hSyncFreq.Numerator,
                        HSyncDen = tm.hSyncFreq.Denominator,
                        VSyncNum = tm.vSyncFreq.Numerator,
                        VSyncDen = tm.vSyncFreq.Denominator,
                        ActiveWidth = tm.activeWidth,
                        ActiveHeight = tm.activeHeight,
                        TotalWidth = tm.totalWidth,
                        TotalHeight = tm.totalHeight,
                        VideoStandard = tm.videoStandard,
                        ScanLineOrdering = tm.scanLineOrdering
                    };
                }
                else
                {
                    // режим цели не пришёл — берём предпочтительный у монитора
                    uint w, h;
                    Ccd.VIDEO_SIGNAL_INFO sig;
                    if (Ccd.TryGetPreferredMode(p.targetInfo.adapterId, p.targetInfo.id, out w, out h, out sig))
                    {
                        rec.Target = new TargetModeRec
                        {
                            PixelRate = sig.pixelRate,
                            HSyncNum = sig.hSyncFreq.Numerator,
                            HSyncDen = sig.hSyncFreq.Denominator,
                            VSyncNum = sig.vSyncFreq.Numerator,
                            VSyncDen = sig.vSyncFreq.Denominator,
                            ActiveWidth = sig.activeWidth,
                            ActiveHeight = sig.activeHeight,
                            TotalWidth = sig.totalWidth,
                            TotalHeight = sig.totalHeight,
                            VideoStandard = sig.videoStandard,
                            ScanLineOrdering = sig.scanLineOrdering
                        };
                    }
                }

                preset.Paths.Add(rec);
            }

            Log.Info("Снимок раскладки '" + name + "': " + preset.Paths.Count + " монитор(ов)");
            return preset;
        }

        // ---------------------------------------------------------------- применение

        public static bool ApplyPreset(Preset preset, out string error)
        {
            error = null;
            if (preset == null || preset.IsEmpty) { error = "пресет пуст"; return false; }

            var candidates = GetCandidates();
            var paths = new List<Ccd.PATH_INFO>();
            var modes = new List<Ccd.MODE_INFO>();

            foreach (var rec in preset.Paths)
            {
                Candidate cand;
                if (!candidates.TryGetValue(rec.TargetKey ?? "", out cand))
                {
                    // запасной вариант: ищем по targetId
                    cand = candidates.Values.FirstOrDefault(c => c.TargetId == rec.TargetId);
                    if (cand == null)
                    {
                        Log.Warn("ApplyPreset: монитор '" + rec.MonitorName + "' (" + rec.TargetKey + ") сейчас не подключён — пропускаю");
                        continue;
                    }
                }

                int srcIdx = modes.Count;
                modes.Add(new Ccd.MODE_INFO
                {
                    infoType = Ccd.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE,
                    id = cand.SourceId,
                    adapterId = cand.SourceAdapter,
                    mode = new Ccd.MODE_UNION
                    {
                        sourceMode = new Ccd.SOURCE_MODE
                        {
                            width = rec.Source.Width,
                            height = rec.Source.Height,
                            pixelFormat = rec.Source.PixelFormat,
                            position = new Ccd.POINTL { x = rec.Source.X, y = rec.Source.Y }
                        }
                    }
                });

                int tgtIdx = modes.Count;
                modes.Add(new Ccd.MODE_INFO
                {
                    infoType = Ccd.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET,
                    id = cand.TargetId,
                    adapterId = cand.TargetAdapter,
                    mode = new Ccd.MODE_UNION
                    {
                        targetMode = new Ccd.VIDEO_SIGNAL_INFO
                        {
                            pixelRate = rec.Target.PixelRate,
                            hSyncFreq = new Ccd.RATIONAL { Numerator = rec.Target.HSyncNum, Denominator = rec.Target.HSyncDen },
                            vSyncFreq = new Ccd.RATIONAL { Numerator = rec.Target.VSyncNum, Denominator = rec.Target.VSyncDen },
                            activeWidth = rec.Target.ActiveWidth,
                            activeHeight = rec.Target.ActiveHeight,
                            totalWidth = rec.Target.TotalWidth,
                            totalHeight = rec.Target.TotalHeight,
                            videoStandard = rec.Target.VideoStandard,
                            scanLineOrdering = rec.Target.ScanLineOrdering
                        }
                    }
                });

                paths.Add(new Ccd.PATH_INFO
                {
                    sourceInfo = new Ccd.PATH_SOURCE_INFO
                    {
                        adapterId = cand.SourceAdapter,
                        id = cand.SourceId,
                        modeInfoIdx = (uint)srcIdx,
                        statusFlags = 0
                    },
                    targetInfo = new Ccd.PATH_TARGET_INFO
                    {
                        adapterId = cand.TargetAdapter,
                        id = cand.TargetId,
                        modeInfoIdx = (uint)tgtIdx,
                        outputTechnology = rec.OutputTechnology,
                        rotation = rec.Rotation,
                        scaling = rec.Scaling,
                        refreshRate = new Ccd.RATIONAL { Numerator = rec.Target.VSyncNum, Denominator = rec.Target.VSyncDen },
                        scanLineOrdering = rec.Target.ScanLineOrdering,
                        targetAvailable = 1,
                        statusFlags = 0
                    },
                    flags = Ccd.DISPLAYCONFIG_PATH_ACTIVE
                });
            }

            if (paths.Count == 0) { error = "ни один монитор из пресета не подключён"; return false; }

            uint flags = Ccd.SDC_APPLY | Ccd.SDC_USE_SUPPLIED_DISPLAY_CONFIG |
                         Ccd.SDC_ALLOW_CHANGES | Ccd.SDC_SAVE_TO_DATABASE;

            int err = Ccd.SetDisplayConfig((uint)paths.Count, paths.ToArray(), (uint)modes.Count, modes.ToArray(), flags);
            if (err != 0)
            {
                error = Ccd.ErrorText(err);
                Log.Error("SetDisplayConfig(пресет) вернул " + Ccd.ErrorText(err));
                return false;
            }

            Log.Info("Пресет '" + preset.Name + "' применён: " + paths.Count + " путь(ей)");
            return true;
        }

        /// <summary>Оставить только основной монитор (без сохранённого снимка).</summary>
        public static bool ApplyOnlyPrimary(string mainKey, out string error)
        {
            error = null;
            Ccd.PATH_INFO[] paths;
            Ccd.MODE_INFO[] modes;
            if (Ccd.Query(Ccd.QDC_ONLY_ACTIVE_PATHS, out paths, out modes) != 0) { error = "QueryDisplayConfig failed"; return false; }

            int keep = -1;
            for (int i = 0; i < paths.Length; i++)
            {
                var p = paths[i];
                if ((p.flags & Ccd.DISPLAYCONFIG_PATH_ACTIVE) == 0) continue;
                var tn = Ccd.GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
                string key = BuildKey(p.targetInfo.adapterId, p.targetInfo.id, tn.monitorDevicePath);
                if (string.Equals(key, mainKey, StringComparison.OrdinalIgnoreCase)) { keep = i; break; }
            }
            if (keep < 0) { error = "основной монитор не найден среди активных"; return false; }

            var outPath = new Ccd.PATH_INFO[1];
            outPath[0] = paths[keep];

            var outModes = new List<Ccd.MODE_INFO>();
            int si = ModeIndex(paths[keep].sourceInfo.modeInfoIdx);
            int ti = ModeIndex(paths[keep].targetInfo.modeInfoIdx);

            if (si >= 0 && si < modes.Length)
            {
                var sm = modes[si];
                sm.mode.sourceMode.position = new Ccd.POINTL { x = 0, y = 0 };
                outPath[0].sourceInfo.modeInfoIdx = (uint)outModes.Count;
                outModes.Add(sm);
            }
            if (ti >= 0 && ti < modes.Length)
            {
                outPath[0].targetInfo.modeInfoIdx = (uint)outModes.Count;
                outModes.Add(modes[ti]);
            }

            uint flags = Ccd.SDC_APPLY | Ccd.SDC_USE_SUPPLIED_DISPLAY_CONFIG |
                         Ccd.SDC_ALLOW_CHANGES | Ccd.SDC_SAVE_TO_DATABASE;
            int err = Ccd.SetDisplayConfig(1, outPath, (uint)outModes.Count, outModes.ToArray(), flags);
            if (err != 0)
            {
                error = Ccd.ErrorText(err);
                Log.Error("ApplyOnlyPrimary: " + Ccd.ErrorText(err));
                return false;
            }
            Log.Info("Оставлен только основной монитор");
            return true;
        }

        /// <summary>Включить все подключённые мониторы (EXTEND).</summary>
        public static bool ApplyExtendAll(out string error)
        {
            error = null;
            // ВАЖНО: SDC_SAVE_TO_DATABASE несовместим с topology-флагами и даёт ERROR_INVALID_PARAMETER
            uint flags = Ccd.SDC_APPLY | Ccd.SDC_TOPOLOGY_EXTEND;
            int err = Ccd.SetDisplayConfig(0, null, 0, null, flags);
            if (err != 0)
            {
                error = Ccd.ErrorText(err);
                Log.Error("ApplyExtendAll: " + Ccd.ErrorText(err));
                return false;
            }
            Log.Info("Включены все мониторы (EXTEND)");
            return true;
        }

        // ---------------------------------------------------------------- основной монитор

        /// <summary>Если основной монитор съехал с (0,0) — сдвигаем всю раскладку обратно.</summary>
        public static bool EnforcePrimary(string mainKey, out string error)
        {
            error = null;
            Ccd.PATH_INFO[] paths;
            Ccd.MODE_INFO[] modes;
            if (Ccd.Query(Ccd.QDC_ONLY_ACTIVE_PATHS, out paths, out modes) != 0) { error = "QueryDisplayConfig failed"; return false; }

            int mainIdx = -1;
            for (int i = 0; i < paths.Length; i++)
            {
                var p = paths[i];
                if ((p.flags & Ccd.DISPLAYCONFIG_PATH_ACTIVE) == 0) continue;
                var tn = Ccd.GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
                string key = BuildKey(p.targetInfo.adapterId, p.targetInfo.id, tn.monitorDevicePath);
                if (string.Equals(key, mainKey, StringComparison.OrdinalIgnoreCase)) { mainIdx = i; break; }
            }
            if (mainIdx < 0) { error = "основной монитор не активен"; return false; }

            int si = ModeIndex(paths[mainIdx].sourceInfo.modeInfoIdx);
            if (si < 0 || si >= modes.Length) { error = "режим источника не найден"; return false; }

            int mx = modes[si].mode.sourceMode.position.x;
            int my = modes[si].mode.sourceMode.position.y;
            if (mx == 0 && my == 0) return false; // уже на месте

            // сдвигаем ВСЕ источники так, чтобы основной встал в (0,0)
            for (int i = 0; i < paths.Length; i++)
            {
                if ((paths[i].flags & Ccd.DISPLAYCONFIG_PATH_ACTIVE) == 0) continue;
                int idx = ModeIndex(paths[i].sourceInfo.modeInfoIdx);
                if (idx < 0 || idx >= modes.Length) continue;
                var sm = modes[idx].mode.sourceMode;
                sm.position = new Ccd.POINTL { x = sm.position.x - mx, y = sm.position.y - my };
                modes[idx].mode.sourceMode = sm;
            }

            uint flags = Ccd.SDC_APPLY | Ccd.SDC_USE_SUPPLIED_DISPLAY_CONFIG |
                         Ccd.SDC_ALLOW_CHANGES | Ccd.SDC_SAVE_TO_DATABASE;
            int err = Ccd.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, flags);
            if (err != 0)
            {
                error = Ccd.ErrorText(err);
                Log.Error("EnforcePrimary: " + Ccd.ErrorText(err));
                return false;
            }
            Log.Info("Основной монитор возвращён в (0,0): сдвиг " + (-mx) + "," + (-my));
            return true;
        }
    }
}

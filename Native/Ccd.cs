using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DisplayManager.Native
{
    /// <summary>Прямые объявления CCD API (QueryDisplayConfig / SetDisplayConfig).</summary>
    internal static class Ccd
    {
        // ---- флаги QueryDisplayConfig / SetDisplayConfig ----
        public const uint QDC_ALL_PATHS = 0x00000001;
        public const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
        public const uint QDC_DATABASE_CURRENT = 0x00000004;
        public const uint QDC_VIRTUAL_MODE_AWARE = 0x00000010;

        public const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
        public const uint SDC_TOPOLOGY_CLONE = 0x00000002;
        public const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
        public const uint SDC_TOPOLOGY_EXTERNAL = 0x00000008;
        public const uint SDC_TOPOLOGY_SUPPLIED = 0x00000010;

        public const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x00000020;
        public const uint SDC_VALIDATE = 0x00000040;
        public const uint SDC_APPLY = 0x00000080;
        public const uint SDC_NO_OPTIMIZATION = 0x00000100;
        public const uint SDC_SAVE_TO_DATABASE = 0x00000200;
        public const uint SDC_ALLOW_CHANGES = 0x00000400;
        public const uint SDC_PATH_PERSIST_IF_REQUIRED = 0x00000800;
        public const uint SDC_FORCE_MODE_ENUMERATION = 0x00001000;
        public const uint SDC_ALLOW_PATH_ORDER_CHANGES = 0x00002000;
        public const uint SDC_VIRTUAL_MODE_AWARE = 0x00008000;

        // ---- DisplayConfigGetDeviceInfo ----
        public const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
        public const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
        public const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE = 3;
        public const int DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME = 4;
        public const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_BASE_TYPE = 6;

        public const uint DISPLAYCONFIG_PATH_ACTIVE = 0x00000001;
        public const uint DISPLAYCONFIG_PATH_MODE_IDX_INVALID = 0xFFFFFFFF;

        public const int DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE = 1;
        public const int DISPLAYCONFIG_MODE_INFO_TYPE_TARGET = 2;
        public const int DISPLAYCONFIG_MODE_INFO_TYPE_DESKTOP_IMAGE = 3;

        public const int ERROR_SUCCESS = 0;
        public const int ERROR_INSUFFICIENT_BUFFER = 122;

        // ---- структуры ----
        [StructLayout(LayoutKind.Sequential)]
        public struct LUID
        {
            public uint LowPart;
            public int HighPart;
            public override string ToString() { return LowPart + ":" + HighPart; }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RATIONAL
        {
            public uint Numerator;
            public uint Denominator;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;   // union: sourceModeInfoIdx (low 16) | cloneGroupId (high 16)
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;   // union: targetModeInfoIdx (low 16) | desktopModeInfoIdx (high 16)
            public int outputTechnology;
            public int rotation;
            public int scaling;
            public RATIONAL refreshRate;
            public int scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_INFO
        {
            public PATH_SOURCE_INFO sourceInfo;
            public PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINTL
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECTL
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SOURCE_MODE
        {
            public uint width;
            public uint height;
            public int pixelFormat;
            public POINTL position;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct VIDEO_SIGNAL_INFO
        {
            public ulong pixelRate;
            public RATIONAL hSyncFreq;
            public RATIONAL vSyncFreq;
            public uint activeWidth;
            public uint activeHeight;
            public uint totalWidth;
            public uint totalHeight;
            public uint videoStandard;     // union (videoStandard | vSyncFreqDivider)
            public int scanLineOrdering;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DESKTOP_IMAGE_INFO
        {
            public POINTL PathSourceSize;
            public RECTL DesktopImageRegion;
            public RECTL DesktopImageClip;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct MODE_UNION
        {
            [FieldOffset(0)] public VIDEO_SIGNAL_INFO targetMode;
            [FieldOffset(0)] public SOURCE_MODE sourceMode;
            [FieldOffset(0)] public DESKTOP_IMAGE_INFO desktopImageInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MODE_INFO
        {
            public int infoType;
            public uint id;
            public LUID adapterId;
            public MODE_UNION mode;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEVICE_INFO_HEADER
        {
            public int type;
            public uint size;
            public LUID adapterId;
            public uint id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct TARGET_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            public uint flags;
            public int outputTechnology;
            public ushort edidManufactureId;
            public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SOURCE_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ADAPTER_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string adapterDevicePath;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TARGET_PREFERRED_MODE
        {
            public DEVICE_INFO_HEADER header;
            public uint width;
            public uint height;
            public VIDEO_SIGNAL_INFO targetMode;
        }

        // ---- импорт ----
        [DllImport("user32.dll")]
        public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        public static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PATH_INFO[] pathInfoArray,
            ref uint numModeInfoArrayElements, [Out] MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        public static extern int SetDisplayConfig(uint numPathArrayElements, [In] PATH_INFO[] pathInfoArray,
            uint numModeInfoArrayElements, [In] MODE_INFO[] modeInfoArray, uint flags);

        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
        private static extern int GetTargetNameNative(ref TARGET_DEVICE_NAME deviceName);

        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
        private static extern int GetSourceNameNative(ref SOURCE_DEVICE_NAME deviceName);

        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
        private static extern int GetAdapterNameNative(ref ADAPTER_DEVICE_NAME deviceName);

        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
        private static extern int GetTargetPreferredModeNative(ref TARGET_PREFERRED_MODE mode);

        // ---- удобные обёртки ----
        public static int Query(uint flags, out PATH_INFO[] paths, out MODE_INFO[] modes)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                uint nPaths, nModes;
                int err = GetDisplayConfigBufferSizes(flags, out nPaths, out nModes);
                if (err != ERROR_SUCCESS) { paths = null; modes = null; return err; }

                var p = new PATH_INFO[nPaths];
                var m = new MODE_INFO[nModes];
                err = QueryDisplayConfig(flags, ref nPaths, p, ref nModes, m, IntPtr.Zero);

                if (err == ERROR_INSUFFICIENT_BUFFER || err == 87 /*ERROR_INVALID_PARAMETER*/)
                {
                    System.Threading.Thread.Sleep(120);
                    continue;
                }
                if (err != ERROR_SUCCESS) { paths = null; modes = null; return err; }

                Array.Resize(ref p, (int)nPaths);
                Array.Resize(ref m, (int)nModes);
                paths = p;
                modes = m;
                return ERROR_SUCCESS;
            }
            paths = null;
            modes = null;
            return ERROR_INSUFFICIENT_BUFFER;
        }

        public static TARGET_DEVICE_NAME GetTargetName(LUID adapter, uint targetId)
        {
            var tn = new TARGET_DEVICE_NAME();
            tn.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
            tn.header.size = (uint)Marshal.SizeOf<TARGET_DEVICE_NAME>();
            tn.header.adapterId = adapter;
            tn.header.id = targetId;
            GetTargetNameNative(ref tn);
            return tn;
        }

        public static SOURCE_DEVICE_NAME GetSourceName(LUID adapter, uint sourceId)
        {
            var sn = new SOURCE_DEVICE_NAME();
            sn.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
            sn.header.size = (uint)Marshal.SizeOf<SOURCE_DEVICE_NAME>();
            sn.header.adapterId = adapter;
            sn.header.id = sourceId;
            GetSourceNameNative(ref sn);
            return sn;
        }

        public static string GetAdapterName(LUID adapter)
        {
            var an = new ADAPTER_DEVICE_NAME();
            an.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME;
            an.header.size = (uint)Marshal.SizeOf<ADAPTER_DEVICE_NAME>();
            an.header.adapterId = adapter;
            an.header.id = 0;
            GetAdapterNameNative(ref an);
            return an.adapterDevicePath ?? "";
        }

        public static bool TryGetPreferredMode(LUID adapter, uint targetId, out uint width, out uint height, out VIDEO_SIGNAL_INFO signal)
        {
            var pm = new TARGET_PREFERRED_MODE();
            pm.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_PREFERRED_MODE;
            pm.header.size = (uint)Marshal.SizeOf<TARGET_PREFERRED_MODE>();
            pm.header.adapterId = adapter;
            pm.header.id = targetId;
            int err = GetTargetPreferredModeNative(ref pm);
            width = pm.width;
            height = pm.height;
            signal = pm.targetMode;
            return err == ERROR_SUCCESS;
        }

        public static string ErrorText(int code)
        {
            switch (code)
            {
                case 0: return "OK";
                case 5: return "ERROR_ACCESS_DENIED";
                case 31: return "ERROR_GEN_FAILURE";
                case 87: return "ERROR_INVALID_PARAMETER";
                case 1168: return "ERROR_NOT_FOUND";
                case 122: return "ERROR_INSUFFICIENT_BUFFER";
                default: return "WinError " + code;
            }
        }
    }
}

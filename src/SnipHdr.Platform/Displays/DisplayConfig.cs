using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SnipHdr.Platform.Displays;

public enum DisplayColorMode
{
    Sdr = 0,
    Wcg = 1,
    Hdr = 2,
}

/// <summary>One active display path, as Windows' display configuration reports it.</summary>
public sealed record DisplayInfo(
    string GdiDeviceName,
    string FriendlyName,
    string DevicePath,
    uint SdrWhiteLevel,
    DisplayColorMode ColorMode,
    bool HdrSupported,
    uint BitsPerColorChannel)
{
    /// <summary>scRGB value of SDR white (1.0 = 80 nits).</summary>
    public double SdrWhiteScale => SdrWhiteLevel / 1000.0;

    public double SdrWhiteNits => SdrWhiteScale * 80;

    public bool IsHdrActive => ColorMode == DisplayColorMode.Hdr;
}

/// <summary>Reads per-display HDR state and SDR white level through QueryDisplayConfig.</summary>
public static class DisplayConfig
{
    public static IReadOnlyList<DisplayInfo> GetActiveDisplays()
        => QueryActivePaths().Select(Describe).ToList();

    /// <summary>
    /// Turns HDR on or off for one display, like the Settings toggle, and waits until Windows reports the new mode.
    /// </summary>
    public static void SetHdr(string gdiDeviceName, bool enable, TimeSpan timeout)
    {
        DISPLAYCONFIG_PATH_INFO path = QueryActivePaths().FirstOrDefault(p => SourceName(p) == gdiDeviceName);
        if (SourceName(path) != gdiDeviceName)
            throw new InvalidOperationException($"No active display named {gdiDeviceName}.");

        // SET_HDR_STATE (Windows 11 24H2+) leaves WCG alone; older builds only have the combined advanced-color switch.
        var hdr = new DISPLAYCONFIG_SET_STATE { value = enable ? 1u : 0u };
        hdr.header = Header<DISPLAYCONFIG_SET_STATE>(SET_HDR_STATE, path.targetInfo.adapterId, path.targetInfo.id);
        if (DisplayConfigSetDeviceInfo(ref hdr) != 0)
        {
            var color = new DISPLAYCONFIG_SET_STATE { value = enable ? 1u : 0u };
            color.header = Header<DISPLAYCONFIG_SET_STATE>(SET_ADVANCED_COLOR_STATE, path.targetInfo.adapterId, path.targetInfo.id);
            Check(DisplayConfigSetDeviceInfo(ref color));
        }

        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (GetActiveDisplays().FirstOrDefault(d => d.GdiDeviceName == gdiDeviceName)?.IsHdrActive != enable)
        {
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException($"{gdiDeviceName} did not switch HDR {(enable ? "on" : "off")}.");
            Thread.Sleep(100);
        }
    }

    /// <summary>
    /// Sets the "SDR content brightness" slider for one HDR display, in nits (80-480 in Settings), and waits until
    /// Windows reports it. Uses the undocumented request type the Settings app uses.
    /// </summary>
    public static void SetSdrWhiteNits(string gdiDeviceName, double nits, TimeSpan timeout)
    {
        DISPLAYCONFIG_PATH_INFO path = QueryActivePaths().FirstOrDefault(p => SourceName(p) == gdiDeviceName);
        if (SourceName(path) != gdiDeviceName)
            throw new InvalidOperationException($"No active display named {gdiDeviceName}.");

        uint level = (uint)Math.Round(Math.Clamp(nits, 80, 480) / 80 * 1000);
        var request = new DISPLAYCONFIG_SET_SDR_WHITE_LEVEL { SDRWhiteLevel = level, finalValue = 1 };
        request.header = Header<DISPLAYCONFIG_SET_SDR_WHITE_LEVEL>(SET_SDR_WHITE_LEVEL, path.targetInfo.adapterId, path.targetInfo.id);
        Check(DisplayConfigSetDeviceInfo(ref request));

        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Math.Abs((long)(GetActiveDisplays().FirstOrDefault(d => d.GdiDeviceName == gdiDeviceName)?.SdrWhiteLevel ?? 0) - level) > 10)
        {
            if (Environment.TickCount64 > deadline)
                throw new TimeoutException($"{gdiDeviceName} did not change SDR white to {nits} nits.");
            Thread.Sleep(100);
        }
    }

    private static DISPLAYCONFIG_PATH_INFO[] QueryActivePaths()
    {
        DISPLAYCONFIG_PATH_INFO[] paths;
        int error;
        do
        {
            Check(GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount));
            paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            error = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (error == 0)
                Array.Resize(ref paths, (int)pathCount);
        }
        while (error == ERROR_INSUFFICIENT_BUFFER);
        Check(error);
        return paths;
    }

    private static string SourceName(DISPLAYCONFIG_PATH_INFO path)
    {
        var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
        source.header = Header<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(GET_SOURCE_NAME, path.sourceInfo.adapterId, path.sourceInfo.id);
        return DisplayConfigGetDeviceInfo(ref source) == 0 ? source.viewGdiDeviceName : "";
    }

    private static DisplayInfo Describe(DISPLAYCONFIG_PATH_INFO path)
    {
        var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
        target.header = Header<DISPLAYCONFIG_TARGET_DEVICE_NAME>(GET_TARGET_NAME, path.targetInfo.adapterId, path.targetInfo.id);
        Check(DisplayConfigGetDeviceInfo(ref target));

        var white = new DISPLAYCONFIG_SDR_WHITE_LEVEL();
        white.header = Header<DISPLAYCONFIG_SDR_WHITE_LEVEL>(GET_SDR_WHITE_LEVEL, path.targetInfo.adapterId, path.targetInfo.id);
        uint whiteLevel = DisplayConfigGetDeviceInfo(ref white) == 0 ? white.SDRWhiteLevel : 1000;

        var (mode, hdrSupported, bits) = ReadColorState(path.targetInfo.adapterId, path.targetInfo.id);

        return new DisplayInfo(
            SourceName(path),
            target.monitorFriendlyDeviceName,
            target.monitorDevicePath,
            whiteLevel,
            mode,
            hdrSupported,
            bits);
    }

    private static (DisplayColorMode Mode, bool HdrSupported, uint Bits) ReadColorState(LUID adapter, uint targetId)
    {
        // The _2 query (Windows 11 24H2+) reports HDR and WCG separately; older builds only report "advanced color".
        var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2();
        info2.header = Header<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(GET_ADVANCED_COLOR_INFO_2, adapter, targetId);
        if (DisplayConfigGetDeviceInfo(ref info2) == 0)
            return ((DisplayColorMode)info2.activeColorMode, (info2.value & (1u << 4)) != 0, info2.bitsPerColorChannel);

        var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
        info.header = Header<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(GET_ADVANCED_COLOR_INFO, adapter, targetId);
        if (DisplayConfigGetDeviceInfo(ref info) != 0)
            return (DisplayColorMode.Sdr, false, 8);

        bool supported = (info.value & 1u) != 0;
        bool enabled = (info.value & 2u) != 0;
        return (enabled ? DisplayColorMode.Hdr : DisplayColorMode.Sdr, supported, info.bitsPerColorChannel);
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header<T>(int type, LUID adapter, uint id) where T : struct
        => new() { type = type, size = Marshal.SizeOf<T>(), adapterId = adapter, id = id };

    private static void Check(int error)
    {
        if (error != 0)
            throw new Win32Exception(error);
    }

    private const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const int GET_SOURCE_NAME = 1;
    private const int GET_TARGET_NAME = 2;
    private const int GET_ADVANCED_COLOR_INFO = 9;
    private const int GET_SDR_WHITE_LEVEL = 11;
    private const int GET_ADVANCED_COLOR_INFO_2 = 15;
    private const int SET_ADVANCED_COLOR_STATE = 10;
    private const int SET_HDR_STATE = 16;
    private const int SET_SDR_WHITE_LEVEL = unchecked((int)0xFFFFFFEE);

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel;
        public byte finalValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SET_STATE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
    }

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_STATE request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref DISPLAYCONFIG_SET_SDR_WHITE_LEVEL request);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public int outputTechnology;
        public int rotation;
        public int scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public int scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    // Only the size matters here; the mode union is never read.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public int infoType;
        public uint id;
        public LUID adapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public int size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public int outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public int colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint value;
        public int colorEncoding;
        public uint bitsPerColorChannel;
        public int activeColorMode;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 request);
}

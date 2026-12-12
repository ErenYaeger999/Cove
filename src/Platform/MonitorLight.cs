using System.Runtime.InteropServices;

namespace Cove;

// DDC/CI may block on the monitor. Call on a worker, never from a paint or drag event.
// The snapshot owns no native handles. Recheck the physical identity before writing.
internal sealed record MonitorLight(string Display, int Level)
{
    internal string? DevicePath { get; private init; }

    internal static bool IsInternal(string display) => Resolve(display) is { Embedded: true };
    internal static MonitorLight? Read(string display) => Access(display, null, null);
    internal bool Write(int level) => DevicePath != null && level is >= 0 and <= 100 &&
        Access(Display, DevicePath, level) != null;

    private static MonitorLight? Access(string display, string? expectedPath, int? requested)
    {
        if (Resolve(display) is not { Embedded: false } route) return null;
        var name = new TargetName
        {
            Type = 2,
            Size = (uint)Marshal.SizeOf<TargetName>(),
            Adapter = route.TargetAdapter,
            Id = route.Target
        };
        if (GetTargetName(ref name) != 0 || string.IsNullOrWhiteSpace(name.Path) ||
            (expectedPath != null && !StringComparer.OrdinalIgnoreCase.Equals(expectedPath, name.Path))) return null;

        nint logical = 0;
        bool ok = EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(handle, ref info)) return false;
            if (!StringComparer.OrdinalIgnoreCase.Equals(display, info.Device)) return true;
            if (logical != 0) return false;
            logical = handle;
            return true;
        }, 0);
        if (!ok || logical == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(logical, out uint count) ||
            count != 1 || !GetPhysicalMonitorsFromHMONITOR(logical, 1, out var physical)) return null;
        try
        {
            const uint Brightness = 2; // MC_CAPS_BRIGHTNESS
            // DXVA2 may return zero for its first valid physical monitor. Its BOOL
            // result and successful capability/brightness reads establish validity.
            nint handle = physical.Handle;
            // A write comes from a successful read of this exact device path. Reuse
            // that capability check, but always refresh the current value and range.
            if (expectedPath == null &&
                (!GetMonitorCapabilities(handle, out uint flags, out _) || (flags & Brightness) == 0)) return null;
            if (!GetMonitorBrightness(handle, out uint min, out uint current, out uint max) ||
                max <= min || current < min || current > max) return null;
            int level = Percent(min, current, max);
            if (requested is int value)
            {
                // A topology change during the DDC read can reassign DISPLAYn to another monitor.
                if (Resolve(display) is not { Embedded: false } check || check.Target != route.Target ||
                    check.TargetAdapter != route.TargetAdapter || GetTargetName(ref name) != 0 ||
                    !StringComparer.OrdinalIgnoreCase.Equals(expectedPath, name.Path)) return null;
                uint raw = NativeLevel(min, value, max);
                if (raw != current && !SetMonitorBrightness(handle, raw)) return null;
                level = Percent(min, raw, max);
            }
            return new MonitorLight(display, level) { DevicePath = name.Path };
        }
        finally { DestroyPhysicalMonitors(1, ref physical); }
    }

    private static int Percent(uint min, uint current, uint max) =>
        (int)(((current - min) * 100UL + (max - min) / 2) / (max - min));

    private static uint NativeLevel(uint min, int level, uint max) =>
        min + (uint)(((max - min) * (ulong)level + 50) / 100);

    // A cloned source may drive multiple physical panels. WMI brightness has no
    // GDI screen selector, so offer it only for the sole active internal panel.
    private static DisplayPath? Resolve(string display)
    {
        const uint ActivePaths = 2;
        if (string.IsNullOrWhiteSpace(display) || GetDisplayConfigBufferSizes(ActivePaths,
            out uint pathCount, out uint modeCount) != 0 || pathCount == 0 || modeCount == 0) return null;
        var paths = new DisplayPath[pathCount];
        if (QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, new Mode[modeCount], 0) != 0)
            return null;
        DisplayPath? match = null;
        int embedded = 0;
        for (int i = 0; i < pathCount; i++)
        {
            var path = paths[i];
            if (path.Embedded) embedded++;
            var info = new SourceName
            {
                Type = 1,
                Size = (uint)Marshal.SizeOf<SourceName>(),
                Adapter = path.SourceAdapter,
                Id = path.Source
            };
            if (GetSourceName(ref info) != 0) return null;
            if (!StringComparer.OrdinalIgnoreCase.Equals(display, info.Device)) continue;
            if (match != null || path.Available == 0) return null;
            match = path;
        }
        return match is { Embedded: true } && embedded != 1 ? null : match;
    }

    // DISPLAYCONFIG_PATH_INFO uses 4-byte aligned LUIDs. Mode data isn't inspected.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct DisplayPath
    {
        public long SourceAdapter;
        public uint Source, SourceMode, SourceFlags;
        public long TargetAdapter;
        public uint Target, TargetMode, Technology, Rotation, Scaling, RateN, RateD, Ordering, Available, TargetFlags, Flags;
        public readonly bool Embedded => Technology is 6 or 11 or 13 or 0x80000000; // LVDS, eDP, embedded UDI, internal
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)] private struct Mode { }
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public uint Type, Size;
        public long Adapter;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Device;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public uint Type, Size;
        public long Adapter;
        public uint Id, Flags, OutputTechnology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Path;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Device;
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PhysicalMonitor { public nint Handle; public fixed char Description[128]; }
    private delegate bool Visit(nint monitor, nint dc, nint rect, nint data);

    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")]
    private static extern int QueryDisplayConfig(uint flags, ref uint count, [Out] DisplayPath[] paths,
        ref uint modeCount, [Out] Mode[] modes, nint topology);
    [DllImport("user32", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int GetSourceName(ref SourceName name);
    [DllImport("user32", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int GetTargetName(ref TargetName name);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, Visit visit, nint data);
    [DllImport("user32")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("dxva2")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2")] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, out PhysicalMonitor item);
    [DllImport("dxva2")] private static extern bool DestroyPhysicalMonitors(uint count, ref PhysicalMonitor item);
    [DllImport("dxva2")] private static extern bool GetMonitorCapabilities(nint monitor, out uint flags, out uint colors);
    [DllImport("dxva2")] private static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2")] private static extern bool SetMonitorBrightness(nint monitor, uint level);
}

using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

/// <summary>An external screen whose brightness can be set over DDC/CI.</summary>
internal sealed record ExternalMonitorBrightness(string DeviceName, string Label, int Percent);

/// <summary>
/// Screen brightness beyond the laptop panel: external screens through the documented
/// DDC/CI monitor configuration API (dxva2), and whether the built-in panel is lit at all.
/// DDC/CI calls take tens of milliseconds each: call these off the UI thread.
/// </summary>
internal static class MonitorBrightnessInterop
{
    private const uint QdcOnlyActivePaths = 0x2;
    private const int OutputTechnologyLvds = 6;
    private const int OutputTechnologyDisplayPortEmbedded = 11;
    private const int OutputTechnologyUdiEmbedded = 13;
    private const uint OutputTechnologyInternal = 0x80000000;
    private const int MonitorInfoSize = 104;

    /// <summary>
    /// Whether a built-in panel is part of the desktop. With the lid closed and only an external
    /// screen in use, the panel still answers brightness queries but changing it shows nothing.
    /// </summary>
    internal static bool IsBuiltInDisplayActive()
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount) != 0)
            {
                return true;
            }
            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[modeCount];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, 0) != 0)
            {
                return true;
            }
            for (var index = 0; index < pathCount; index++)
            {
                var technology = paths[index].TargetInfo.OutputTechnology;
                if (technology is OutputTechnologyLvds or OutputTechnologyDisplayPortEmbedded or OutputTechnologyUdiEmbedded
                    || unchecked((uint)technology) == OutputTechnologyInternal)
                {
                    return true;
                }
            }
            return false;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Unknown: keep the built-in slider rather than hide a working one.
            return true;
        }
    }

    /// <summary>The screens that report a brightness over DDC/CI, in screen order.</summary>
    internal static IReadOnlyList<ExternalMonitorBrightness> ReadExternalMonitors()
    {
        var result = new List<ExternalMonitorBrightness>();
        foreach (var (monitor, deviceName) in EnumerateMonitors())
        {
            WithPhysicalMonitors(monitor, physical =>
            {
                foreach (var item in physical)
                {
                    if (GetMonitorBrightness(item.Handle, out var minimum, out var current, out var maximum)
                        && maximum > minimum)
                    {
                        var percent = (int)Math.Round((current - minimum) * 100d / (maximum - minimum));
                        result.Add(new ExternalMonitorBrightness(deviceName, LabelOf(item.Description, result.Count), Math.Clamp(percent, 0, 100)));
                        return;
                    }
                }
            });
        }
        return result;
    }

    /// <summary>Sets the brightness of the screen with this GDI device name, in percent.</summary>
    internal static bool SetExternalBrightness(string deviceName, int percent)
    {
        var done = false;
        foreach (var (monitor, name) in EnumerateMonitors())
        {
            if (!string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            WithPhysicalMonitors(monitor, physical =>
            {
                foreach (var item in physical)
                {
                    if (GetMonitorBrightness(item.Handle, out var minimum, out _, out var maximum) && maximum > minimum)
                    {
                        var value = minimum + (uint)Math.Round((maximum - minimum) * Math.Clamp(percent, 0, 100) / 100d);
                        done |= SetMonitorBrightness(item.Handle, value);
                    }
                }
            });
        }
        return done;
    }

    private static string LabelOf(string description, int index)
    {
        var text = description.Trim();
        return text.Length == 0 || text.Contains("Generic", StringComparison.OrdinalIgnoreCase)
            || text.Contains("通用", StringComparison.Ordinal)
            ? $"外接屏 {index + 1}"
            : text;
    }

    private static List<(nint Monitor, string DeviceName)> EnumerateMonitors()
    {
        var monitors = new List<(nint, string)>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfoEx { Size = MonitorInfoSize };
            if (GetMonitorInfoW(monitor, ref info))
            {
                monitors.Add((monitor, info.DeviceName));
            }
            return true;
        }, 0);
        return monitors;
    }

    private static void WithPhysicalMonitors(nint monitor, Action<PhysicalMonitor[]> action)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0)
        {
            return;
        }
        var physical = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, physical))
        {
            return;
        }
        try
        {
            action(physical);
        }
        finally
        {
            DestroyPhysicalMonitors(count, physical);
        }
    }

    private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public int MonitorLeft, MonitorTop, MonitorRight, MonitorBottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public uint AdapterIdLow;
        public int AdapterIdHigh;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public uint AdapterIdLow;
        public int AdapterIdHigh;
        public uint Id;
        public uint ModeInfoIdx;
        public int OutputTechnology;
        public int Rotation;
        public int Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public int ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo SourceInfo;
        public DisplayConfigPathTargetInfo TargetInfo;
        public uint Flags;
    }

    // DISPLAYCONFIG_MODE_INFO is 64 bytes; only its size matters here.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DisplayConfigModeInfo
    {
        public int InfoType;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out int pathCount, out int modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref int pathCount, [Out] DisplayConfigPathInfo[] paths,
        ref int modeCount, [Out] DisplayConfigModeInfo[] modes, nint topologyId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorBrightness(nint monitor, out uint minimum, out uint current, out uint maximum);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMonitorBrightness(nint monitor, uint brightness);
}

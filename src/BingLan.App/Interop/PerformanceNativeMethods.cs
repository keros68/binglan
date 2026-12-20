using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

internal static class PerformanceNativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime64
    {
        internal uint Low;
        internal uint High;

        internal ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    internal struct MemoryStatusEx
    {
        internal uint Length;
        internal uint MemoryLoad;
        internal ulong TotalPhys;
        internal ulong AvailPhys;
        internal ulong TotalPageFile;
        internal ulong AvailPageFile;
        internal ulong TotalVirtual;
        internal ulong AvailVirtual;
        internal ulong AvailExtendedVirtual;

        internal static MemoryStatusEx Create() =>
            new() { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
    }

    internal const string ProcessorTimeCounterPath = @"\Processor Information(_Total)\% Processor Time";
    internal const uint PdhStatusSuccess = 0;
    internal const uint PdhCStatusValidData = 0x00000000;
    internal const uint PdhCStatusNewData = 0x00000001;
    internal const uint PdhFmtDouble = 0x00000200;
    internal const uint PdhFmtNoCap100 = 0x00008000;

    // Matches native PDH_FMT_COUNTERVALUE: 4-byte DWORD CStatus + 4-byte alignment padding
    // + 8-byte double value union member (total 16 bytes on both x86 and x64).
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    internal struct PdhFmtCounterValueDouble
    {
        [FieldOffset(0)]
        internal uint CStatus;

        [FieldOffset(8)]
        internal double DoubleValue;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetSystemTimes(
        out FileTime64 idleTime,
        out FileTime64 kernelTime,
        out FileTime64 userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // MIB_IF_ROW2 is 1352 bytes; GetIfEntry2 looks the row up by InterfaceIndex (offset 8)
    // when the LUID is zero. Byte 1152 is InterfaceAndOperStatusFlags, bit 0 HardwareInterface.
    private const int MibIfRow2Size = 1352;
    private const int MibIfRow2InterfaceIndexOffset = 8;
    private const int MibIfRow2FlagsOffset = 1152;
    private const byte HardwareInterfaceFlag = 0x01;

    [DllImport("iphlpapi.dll")]
    private static extern int GetIfEntry2(nint row);

    /// <summary>Whether Windows marks the interface as a physical adapter; null if it cannot tell.</summary>
    internal static bool? IsHardwareInterface(int interfaceIndex)
    {
        if (interfaceIndex <= 0)
        {
            return null;
        }
        var row = Marshal.AllocHGlobal(MibIfRow2Size);
        try
        {
            for (var offset = 0; offset < MibIfRow2Size; offset += sizeof(long))
            {
                Marshal.WriteInt64(row, offset, 0);
            }
            Marshal.WriteInt32(row, MibIfRow2InterfaceIndexOffset, interfaceIndex);
            return GetIfEntry2(row) == 0
                ? (Marshal.ReadByte(row, MibIfRow2FlagsOffset) & HardwareInterfaceFlag) != 0
                : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(row);
        }
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint PdhOpenQueryW(
        string? dataSource,
        nuint userData,
        out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern uint PdhAddEnglishCounterW(
        nint query,
        string fullCounterPath,
        nuint userData,
        out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhGetFormattedCounterValue(
        nint counter,
        uint format,
        out uint counterType,
        out PdhFmtCounterValueDouble value);

    [DllImport("pdh.dll", ExactSpelling = true)]
    internal static extern uint PdhCloseQuery(nint query);
}

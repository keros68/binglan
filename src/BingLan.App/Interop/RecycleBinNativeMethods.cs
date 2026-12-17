using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

internal static class RecycleBinNativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInfo
    {
        public uint Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int Query(string? rootPath, ref RecycleBinInfo info);

    internal static bool IsKnownEmpty()
    {
        // shellapi.h uses 1-byte packing on x86. Only the 64-bit build uses this
        // optional check. An unknown count leaves confirmation to the Shell.
        if (!Environment.Is64BitProcess) return false;
        var info = new RecycleBinInfo { Size = (uint)Marshal.SizeOf<RecycleBinInfo>() };
        return Query(null, ref info) == 0 && info.Items == 0;
    }

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int Empty(nint owner, string? rootPath, uint flags);
}

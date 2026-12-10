using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

/// <summary>Shell change notifications (<c>SHChangeNotifyRegister</c>) for one shell folder.</summary>
internal static class ShellChangeNotifyNativeMethods
{
    internal const int CsidlBitBucket = 0x000A;

    // Shell-level and interrupt-level sources, delivered with SHChangeNotification_Lock.
    internal const int ShcnrfInterruptLevel = 0x0001;
    internal const int ShcnrfShellLevel = 0x0002;
    internal const int ShcnrfNewDelivery = 0x8000;

    internal const int ShcneAllEvents = 0x7FFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ShChangeNotifyEntry
    {
        public nint Pidl;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Recursive;
    }

    [DllImport("shell32.dll")]
    internal static extern int SHGetSpecialFolderLocation(nint hwndOwner, int csidl, out nint pidl);

    [DllImport("shell32.dll")]
    internal static extern uint SHChangeNotifyRegister(
        nint hwnd,
        int sources,
        int events,
        uint message,
        int entryCount,
        [In] ShChangeNotifyEntry[] entries);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SHChangeNotifyDeregister(uint registration);

    [DllImport("shell32.dll")]
    internal static extern nint SHChangeNotification_Lock(nint memory, uint processId, out nint pidls, out int eventId);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SHChangeNotification_Unlock(nint locked);

    [DllImport("ole32.dll")]
    internal static extern void CoTaskMemFree(nint memory);
}

using System.Runtime.InteropServices;
using System.Text;

namespace BingLan.App.Interop;

internal enum ToolbarClickResult { Unavailable, PressPending, ReleasePending, Delivered }

internal static partial class DockNativeMethods
{
    internal const long WsExNoActivate = 0x08000000L;

    internal const uint ProcessQueryLimitedInformation = 0x1000;
    internal const uint DwmwaExtendedFrameBounds = 9;
    internal const uint DwmwaCloaked = 14;
    internal const uint GaRoot = 2;
    internal const uint GaRootOwner = 3;

    internal const int SwMinimize = 6;
    internal const int SwRestore = 9;
    internal const uint AsfwAny = 0xFFFFFFFF;

    internal const uint EventSystemForeground = 0x0003;
    internal const uint EventSystemMinimizeStart = 0x0016;
    internal const uint EventSystemMinimizeEnd = 0x0017;
    internal const uint EventSystemDesktopSwitch = 0x0020;
    internal const uint EventObjectCreate = 0x8000;
    internal const uint EventObjectShow = 0x8002;
    internal const uint EventObjectHide = 0x8003;
    internal const uint EventObjectReorder = 0x8004;
    internal const uint EventObjectNameChange = 0x800C;
    internal const uint EventObjectStateChange = 0x800A;
    internal const uint EventObjectLocationChange = 0x800B;
    internal const uint EventObjectCloaked = 0x8017;
    internal const uint EventObjectUncloaked = 0x8018;
    internal const uint WineventOutOfContext = 0x0000;
    internal const uint WineventSkipOwnProcess = 0x0002;
    internal const int ObjidWindow = 0;

    internal const uint AbmNew = 0x00000000;
    internal const uint AbmRemove = 0x00000001;
    internal const uint AbmQueryPos = 0x00000002;
    internal const uint AbmSetPos = 0x00000003;
    internal const uint AbmActivate = 0x00000006;
    internal const uint AbmWindowPosChanged = 0x00000009;
    internal const int AbnPosChanged = 1;
    internal const int AbnFullScreenApp = 2;

    internal const uint WmNull = 0x0000;
    internal const int WmActivate = 0x0006;
    internal const ushort WaInactive = 0;
    internal const int WmWindowPosChanged = 0x0047;
    internal const int WmDisplayChange = 0x007E;
    internal const int WmDpiChanged = 0x02E0;
    internal const uint WmGetIcon = 0x007F;
    internal const uint WmSysCommand = 0x0112;
    internal const int ScClose = 0xF060;

    internal const int IconSmall = 0;
    internal const int IconBig = 1;
    internal const int IconSmall2 = 2;
    internal const int GclpHIcon = -14;
    internal const int GclpHIconSm = -34;
    internal const uint SmtoAbortIfHung = 0x0002;

    internal const uint ShgfiDisplayName = 0x00000200;
    internal const uint ShgfiSysIconIndex = 0x00004000;
    internal const uint ShgfiUseFileAttributes = 0x00000010;
    internal const uint ShgfiPidl = 0x00000008;
    internal const uint FileAttributeNormal = 0x00000080;
    internal const int ShilExtraLarge = 2;
    internal const int ShilJumbo = 4;
    internal const uint IldTransparent = 0x00000001;

    internal static readonly nint HwndNoTopmost = -2;
    internal static readonly nint HwndTop = 0;
    internal static readonly nint HwndBottom = 1;
    internal static readonly nint HwndTopmost = -1;
    internal const uint SwpAsyncWindowPos = 0x4000;

    internal const uint MonitorDefaultToNearest = 2;
    internal const uint MonitorInfoPrimary = 1;
    internal const int MdtEffectiveDpi = 0;

    internal static readonly Guid PropertyStoreId = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    internal static readonly Guid ImageListId = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    internal static readonly PropertyKey AppUserModelIdKey =
        new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    internal delegate bool MonitorEnumProc(
        nint monitor,
        nint deviceContext,
        ref NativeRect monitorRectangle,
        nint data);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;

        internal readonly bool ContainsPoint(int x, int y) =>
            x >= Left && x < Right && y >= Top && y < Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AppBarData
    {
        internal uint Size;
        internal nint Window;
        internal uint CallbackMessage;
        internal uint Edge;
        internal NativeRect Rectangle;
        internal nint Parameter;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MonitorInfo
    {
        internal uint Size;
        internal NativeRect Monitor;
        internal NativeRect WorkArea;
        internal uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ShFileInfo
    {
        internal nint Icon;
        internal int IconIndex;
        internal uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        internal string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        internal string TypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FlashWindowInfo
    {
        internal uint Size;
        internal nint Window;
        internal uint Flags;
        internal uint Count;
        internal uint Timeout;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        internal readonly Guid FormatId = formatId;
        internal readonly uint PropertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        internal ushort ValueType;
        internal ushort Reserved1;
        internal ushort Reserved2;
        internal ushort Reserved3;
        internal nint Value;
        internal nint Value2;
    }

    internal const ushort VtLpwstr = 31;

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint propertyCount);

        [PreserveSig]
        int GetAt(uint propertyIndex, out PropertyKey key);

        [PreserveSig]
        int GetValue(in PropertyKey key, out PropVariant value);

        [PreserveSig]
        int SetValue(in PropertyKey key, in PropVariant value);

        [PreserveSig]
        int Commit();
    }

    [ComImport]
    [Guid("B63EA76D-1F85-456F-A19C-48159EFA858B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItemArray
    {
        [PreserveSig]
        int BindToHandler(nint bindContext, in Guid handlerId, in Guid interfaceId, out nint result);

        [PreserveSig]
        int GetPropertyStore(uint flags, in Guid interfaceId, out nint store);

        [PreserveSig]
        int GetPropertyDescriptionList(nint key, in Guid interfaceId, out nint descriptions);

        [PreserveSig]
        int GetAttributes(uint flags, uint mask, out uint attributes);

        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetItemAt(uint index, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(nint bindContext, in Guid handlerId, in Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out IEnumShellItems result);

        [PreserveSig]
        int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem parent);

        [PreserveSig]
        int GetDisplayName(uint nameKind, out nint name);
    }

    [ComImport]
    [Guid("70629033-E363-4A28-A567-0DB78006E6D7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumShellItems
    {
        [PreserveSig]
        int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IShellItem item, out uint fetched);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    internal static extern int SHGetKnownFolderItem(in Guid folderId, uint flags, nint token,
        in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            uint options,
            out uint processId);

        [PreserveSig]
        int ActivateForFile(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.Interface)] IShellItemArray itemArray,
            [MarshalAs(UnmanagedType.LPWStr)] string? verb,
            out uint processId);

        [PreserveSig]
        int ActivateForProtocol(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.Interface)] IShellItemArray itemArray,
            out uint processId);
    }

    [ComImport]
    [Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    internal sealed class ApplicationActivationManager;

    [DllImport("user32.dll")]
    internal static extern int GetWindowTextLengthW(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowTextW(nint hwnd, StringBuilder text, int maximumCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClassNameW(nint hwnd, StringBuilder className, int maximumCount);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassNameW(nint hwnd, Span<char> className, int maximumCount);

    internal static ReadOnlySpan<char> ReadClassName(nint hwnd, Span<char> buffer) =>
        buffer[..GetClassNameW(hwnd, buffer, buffer.Length)];

    [DllImport("user32.dll")]
    internal static extern nint GetDesktopWindow();

    [DllImport("user32.dll")]
    internal static extern nint GetShellWindow();

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    internal static extern nint SendMessageTimeoutW(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        uint flags,
        uint timeout,
        out nint result);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint window, ref NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out NativeRect bounds);

    // A toolbar's MSAA default action may move the physical cursor. Keep both messages
    // on the verified control, even if its parent is hidden or on a negative-origin monitor.
    internal static ToolbarClickResult RequestToolbarClick(nint toolbar, uint processId, int screenX, int screenY,
        bool contextMenu, Action? markIssued)
    {
        const uint wmLeftDown = 0x0201, wmLeftUp = 0x0202, wmRightDown = 0x0204, wmRightUp = 0x0205;
        const uint wmCancelMode = 0x001F, smtoErrorOnExit = 0x0020;
        const int mkLeftButton = 1, mkRightButton = 2;
        var thread = NativeMethods.GetWindowThreadProcessId(toolbar, out var owner);
        var point = new NativePoint { X = screenX, Y = screenY };
        if (thread == 0 || owner != processId || !IsWindowEnabled(toolbar) || !IsWindowEnabled(GetAncestor(toolbar, GaRoot))
            || !ScreenToClient(toolbar, ref point) || !GetClientRect(toolbar, out var client)
            || !client.ContainsPoint(point.X, point.Y) || point.X > short.MaxValue || point.Y > short.MaxValue)
            return ToolbarClickResult.Unavailable;
        var location = point.X | (point.Y << 16);
        bool SameToolbar() => NativeMethods.GetWindowThreadProcessId(toolbar, out var pid) == thread && pid == processId
            && ReadClassName(toolbar, stackalloc char[32]).SequenceEqual("ToolbarWindow32");
        bool Send(uint message, int keys) => SendMessageTimeoutW(toolbar, message, keys, location,
            SmtoAbortIfHung | smtoErrorOnExit, 500, out _) != 0;
        if (!SameToolbar()) return ToolbarClickResult.Unavailable;
        markIssued?.Invoke();
        if (!Send(contextMenu ? wmRightDown : wmLeftDown, contextMenu ? mkRightButton : mkLeftButton))
        {
            if (SameToolbar()) PostMessageW(toolbar, wmCancelMode, 0, 0);
            return ToolbarClickResult.PressPending;
        }
        // Always finish the press after a focus transfer. A synchronous popup may hold
        // the release handler until dismissal, so never cancel or replay that request.
        if (!SameToolbar()) return ToolbarClickResult.PressPending;
        return Send(contextMenu ? wmRightUp : wmLeftUp, 0)
            ? ToolbarClickResult.Delivered : ToolbarClickResult.ReleasePending;
    }

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    internal static extern nint GetClassLongPtr(nint hwnd, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(nint handle);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    internal static extern nint GetLastActivePopup(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowEnabled(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FlashWindowEx(ref FlashWindowInfo info);

    [DllImport("user32.dll")]
    internal static extern uint RegisterWindowMessageW([MarshalAs(UnmanagedType.LPWStr)] string message);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterShellHookWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeregisterShellHookWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool MoveWindow(
        nint hwnd,
        int x,
        int y,
        int width,
        int height,
        [MarshalAs(UnmanagedType.Bool)] bool repaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint hwnd, out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDisplayMonitors(
        nint deviceContext,
        nint clipRectangle,
        MonitorEnumProc callback,
        nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo monitorInfo);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool K32EnumProcesses([Out] uint[] ids, uint bufferBytes, out uint bytesWritten);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern nint OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    internal const uint Th32csSnapProcess = 0x00000002;
    internal static readonly nint InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ProcessEntry32W
    {
        internal uint Size;
        internal uint Usage;
        internal uint ProcessId;
        internal nuint DefaultHeapId;
        internal uint ModuleId;
        internal uint Threads;
        internal uint ParentProcessId;
        internal int PriClassBase;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        internal string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32FirstW(nint snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32NextW(nint snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetProcessTimes(
        nint process,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryFullProcessImageNameW(
        nint process,
        uint flags,
        StringBuilder executableName,
        ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint GetLongPathNameW(
        string shortPath,
        StringBuilder longPath,
        uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetApplicationUserModelId(
        nint process,
        ref uint applicationUserModelIdLength,
        StringBuilder? applicationUserModelId);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(
        nint hwnd,
        uint attribute,
        out int value,
        int valueSize);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(
        nint hwnd,
        uint attribute,
        out NativeRect value,
        int valueSize);

    [DllImport("shell32.dll")]
    internal static extern nuint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll")]
    private static extern nint GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    internal static extern nint SetThreadDpiAwarenessContext(nint context);

    // Worker threads can otherwise receive virtualized coordinates for a physical
    // monitor rectangle. Restore the pool thread's own context after the shell call.
    internal static Func<T> WithCallerDpi<T>(Func<T> call)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)) return call;
        var context = GetThreadDpiAwarenessContext();
        return () =>
        {
            var previous = SetThreadDpiAwarenessContext(context);
            try { return call(); }
            finally { if (previous != 0) SetThreadDpiAwarenessContext(previous); }
        };
    }

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    internal static extern nint SHGetFileInfoW(
        string path,
        uint fileAttributes,
        ref ShFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    internal static extern nint SHGetFileInfoW(
        nint itemIdList,
        uint fileAttributes,
        ref ShFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHParseDisplayName(
        string name,
        nint bindContext,
        out nint itemIdList,
        uint attributesIn,
        out uint attributesOut);

    [DllImport("shell32.dll")]
    internal static extern void ILFree(nint itemIdList);

    [DllImport("shell32.dll")]
    internal static extern int SHCreateShellItemArrayFromIDLists(
        uint count,
        [In] nint[] itemIdLists,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemArray itemArray);

    [DllImport("shell32.dll")]
    internal static extern int SHCreateShellItemArrayFromDataObject(
        [MarshalAs(UnmanagedType.Interface)] System.Runtime.InteropServices.ComTypes.IDataObject data,
        in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemArray itemArray);

    [DllImport("shell32.dll")]
    internal static extern int SHGetImageList(int imageList, in Guid interfaceId, out nint list);

    [DllImport("shell32.dll")]
    internal static extern int SHGetPropertyStoreForWindow(
        nint hwnd,
        in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore propertyStore);

    [DllImport("ole32.dll")]
    internal static extern int PropVariantClear(ref PropVariant value);

    [DllImport("comctl32.dll")]
    internal static extern nint ImageList_GetIcon(nint list, int index, uint flags);

    [DllImport("shcore.dll")]
    internal static extern int GetDpiForMonitor(
        nint monitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);
}

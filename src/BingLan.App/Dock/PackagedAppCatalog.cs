using System.Runtime.InteropServices;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

internal static class PackagedAppCatalog
{
    private static readonly Guid AppsFolder = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
    private static readonly Guid EnumItems = new("94F60519-2850-4924-AA5A-D15E84868039");
    private const uint ParentRelativeParsing = 0x80018001;
    private const uint NormalDisplay = 0;
    private const uint CoInitMultithreaded = 0;
    private static readonly object Gate = new();
    private static Task<(string Id, string Name)[]>? _scan;
    private static (string Id, string Name)[] _previous = [];
    private static long _started;

    // Share one background enumeration across the picker and launcher. Only
    // strings cross apartments; each caller creates its own mutable pins.
    internal static Task<(string Id, string Name)[]> ReadAsync()
    {
        lock (Gate)
        {
            if (_scan is not null)
            {
                if (!_scan.IsCompleted) return _scan;
                var usable = _scan.IsCompletedSuccessfully && _scan.Result.Length > 0;
                var lifetime = usable ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(15);
                if (Environment.TickCount64 - _started < lifetime.TotalMilliseconds) return _scan;
                // Keep at most one generation so a removed app cannot survive repeated failures.
                _previous = usable ? _scan.Result : [];
            }
            _started = Environment.TickCount64;
            return _scan = Task.Run(Read);
        }
    }

    // Only a cold scan waits. Readers keep the last usable list during refresh.
    internal static (string Id, string Name)[] GetAvailable(Task<(string Id, string Name)[]> scan)
    {
        (string Id, string Name)[] previous;
        lock (Gate) previous = _previous;
        if (!scan.IsCompleted && previous.Length > 0) return previous;
        try
        {
            if (scan.Wait(TimeSpan.FromMilliseconds(500)) && scan.Result.Length > 0)
                return scan.Result;
        }
        catch (AggregateException ex)
        {
            System.Diagnostics.Debug.WriteLine($"读取 Windows 应用列表失败：{ex.GetBaseException().GetType().Name}");
        }
        return previous;
    }

    private static (string Id, string Name)[] Read()
    {
        var hr = DesktopDoubleClickNativeMethods.CoInitializeEx(0, CoInitMultithreaded);
        if (hr < 0) return [];
        try { return EnumerateApps(); }
        finally { DesktopDoubleClickNativeMethods.CoUninitialize(); }
    }

    private static (string Id, string Name)[] EnumerateApps()
    {
        var result = new List<(string, string)>();
        DockNativeMethods.IShellItem? folder = null;
        DockNativeMethods.IEnumShellItems? items = null;
        try
        {
            if (DockNativeMethods.SHGetKnownFolderItem(AppsFolder, 0, 0, typeof(DockNativeMethods.IShellItem).GUID,
                    out folder) != 0
                || folder.BindToHandler(0, EnumItems, typeof(DockNativeMethods.IEnumShellItems).GUID, out items) != 0)
                return [];

            while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1)
            {
                try
                {
                    var id = ReadName(item, ParentRelativeParsing);
                    if (id is not null && PackagedAppRules.IsPackageEntry(id)
                        && ReadName(item, NormalDisplay) is { } name)
                        result.Add((id, name));
                }
                finally { Marshal.ReleaseComObject(item); }
            }
        }
        finally
        {
            if (items is not null) Marshal.ReleaseComObject(items);
            if (folder is not null) Marshal.ReleaseComObject(folder);
        }
        return result.ToArray();
    }

    private static string? ReadName(DockNativeMethods.IShellItem item, uint kind)
    {
        if (item.GetDisplayName(kind, out var name) != 0 || name == 0) return null;
        try { return Marshal.PtrToStringUni(name); }
        finally { Marshal.FreeCoTaskMem(name); }
    }
}

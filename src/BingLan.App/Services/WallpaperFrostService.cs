using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Services;

/// <summary>
/// Keeps one background image per monitor for frosted cards or automatic ink. When only ink is
/// needed the cache is smaller and skips the blur. Wallpaper and display notifications trigger
/// background work. Live and unreadable wallpaper fall back to the card material.
/// </summary>
internal static class WallpaperFrostService
{
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(300);
    private static IReadOnlyList<(PixelRect Bounds, WallpaperFrost Frost)> _screens = [];
    private static DispatcherTimer? _settleTimer;
    private static RegistryKey? _desktopKey;
    private static EventWaitHandle? _desktopKeyChanged;
    private static RegisteredWaitHandle? _desktopKeyWait;
    private static int _generation;
    private static bool _liveWallpaper;
    private static bool _running;
    private static bool _frosted;
    private static bool _sampleInk;

    /// <summary>Raised on the UI thread when cards should cut their backing out again.</summary>
    internal static event Action? Changed;

    /// <summary>A still picture used instead of the desktop wallpaper, for tests and sample pictures.</summary>
    internal static string? WallpaperForTests { get; set; }

    internal static bool IsAvailable => _running && !_liveWallpaper && _screens.Count > 0;

    /// <summary>Starts or stops with the desktop style; call on the UI thread.</summary>
    internal static void SetEnabled(bool enabled, bool sampleInk = false)
    {
        if (_frosted == enabled && _sampleInk == sampleInk)
        {
            return;
        }
        var wasRunning = _running;
        _frosted = enabled;
        _sampleInk = sampleInk;
        _running = enabled || sampleInk;
        if (_running)
        {
            if (!wasRunning)
            {
                _settleTimer ??= CreateSettleTimer();
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                WatchDesktopKey();
            }
            Refresh();
            return;
        }

        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _settleTimer?.Stop();
        _generation++;
        _desktopKeyWait?.Unregister(null);
        _desktopKeyWait = null;
        _desktopKey?.Dispose();
        _desktopKey = null;
        _desktopKeyChanged?.Dispose();
        _desktopKeyChanged = null;
        _screens = [];
        _liveWallpaper = false;
    }

    /// <summary>The blurred wallpaper of the monitor a window is mostly on, and that monitor's bounds.</summary>
    internal static (PixelRect Bounds, WallpaperFrost Frost)? For(PixelRect window)
    {
        if (!IsAvailable)
        {
            return null;
        }
        (PixelRect Bounds, WallpaperFrost Frost)? best = null;
        long bestArea = 0;
        foreach (var screen in _screens)
        {
            var width = Math.Min(window.Right, screen.Bounds.Right) - Math.Max(window.Left, screen.Bounds.Left);
            var height = Math.Min(window.Bottom, screen.Bounds.Bottom) - Math.Max(window.Top, screen.Bounds.Top);
            if (width > 0 && height > 0 && (long)width * height > bestArea)
            {
                bestArea = (long)width * height;
                best = screen;
            }
        }
        return best;
    }

    /// <summary>Monitors moved or changed size: drop the pictures that no longer fit and make new ones.</summary>
    internal static void OnDisplayChanged()
    {
        if (!_running)
        {
            return;
        }
        var bounds = MonitorCatalog.GetAll().Select(monitor => monitor.Bounds).ToHashSet();
        if (_screens.Any(screen => !bounds.Contains(screen.Bounds)))
        {
            _screens = _screens.Where(screen => bounds.Contains(screen.Bounds)).ToList();
            Changed?.Invoke();
        }
        Schedule();
    }

    /// <summary>Live wallpaper programs start and stop without any notification; look again when the desktop shows.</summary>
    internal static void RecheckLiveWallpaper()
    {
        if (!_running)
        {
            return;
        }
        var live = WallpaperForTests is null && HasLiveWallpaper();
        if (live == _liveWallpaper)
        {
            return;
        }
        _liveWallpaper = live;
        if (!live && _screens.Count == 0)
        {
            Schedule();
        }
        Changed?.Invoke();
    }

    private static DispatcherTimer CreateSettleTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SettleDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Refresh();
        };
        return timer;
    }

    private static void Schedule()
    {
        _settleTimer?.Stop();
        _settleTimer?.Start();
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            _settleTimer?.Dispatcher.BeginInvoke(Schedule);
        }
    }

    // Slide shows and Windows spotlight write these values without always broadcasting a change.
    private static void WatchDesktopKey()
    {
        try
        {
            _desktopKey = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (_desktopKey is null)
            {
                return;
            }
            _desktopKeyChanged = new AutoResetEvent(false);
            if (!ArmDesktopKey())
            {
                return;
            }
            _desktopKeyWait = ThreadPool.RegisterWaitForSingleObject(_desktopKeyChanged, (_, _) =>
            {
                _settleTimer?.Dispatcher.BeginInvoke(() =>
                {
                    if (_running && ArmDesktopKey())
                    {
                        Schedule();
                    }
                });
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The system notification alone still covers ordinary wallpaper changes.
        }
    }

    private static bool ArmDesktopKey()
    {
        const int notifyValues = 0x4;
        const int threadAgnostic = 0x10000000;
        return _desktopKey is { } key && _desktopKeyChanged is { } changed
            && RegNotifyChangeKeyValue(key.Handle, false, notifyValues | threadAgnostic, changed.SafeWaitHandle, true) == 0;
    }

    private static void Refresh()
    {
        if (!_running || _settleTimer is not { } timer)
        {
            return;
        }
        var generation = ++_generation;
        var monitors = MonitorCatalog.GetAll();
        var picture = WallpaperForTests;
        var frosted = _frosted;
        var sampleInk = _sampleInk;
        var dispatcher = timer.Dispatcher;
        Task.Run(() =>
        {
            IReadOnlyList<(PixelRect, WallpaperFrost)> screens = [];
            var live = false;
            try
            {
                live = picture is null && HasLiveWallpaper();
                var blur = frosted && TransparencyEnabled();
                if (!live && (blur || sampleInk))
                {
                    screens = picture is null ? Load(monitors, blur) : Load(monitors, picture, blur);
                }
            }
            catch (Exception ex) when (IsWallpaperError(ex))
            {
                RuntimeDiagnostics.RecordDetail("Frost", $"壁纸读取失败：{ex.GetType().Name}");
            }
            dispatcher.BeginInvoke(() =>
            {
                // A newer request is already on its way; its result is the one that counts.
                if (generation != _generation || !_running)
                {
                    return;
                }
                _screens = screens;
                _liveWallpaper = live;
                Changed?.Invoke();
            });
        });
    }

    private static bool IsWallpaperError(Exception ex) =>
        ex is COMException or IOException or UnauthorizedAccessException
            or NotSupportedException or InvalidOperationException or ArgumentException or InvalidCastException
            or FileFormatException or OutOfMemoryException or OverflowException;

    private static List<(PixelRect, WallpaperFrost)> Load(IReadOnlyList<MonitorSnapshot> monitors, bool blur)
    {
        var result = new List<(PixelRect, WallpaperFrost)>();
        var wallpaper = (IDesktopWallpaper)new DesktopWallpaper();
        try
        {
            var fit = (WallpaperFit)wallpaper.GetPosition();
            var color = wallpaper.GetBackgroundColor();
            var background = ((byte)color, (byte)(color >> 8), (byte)(color >> 16));
            var count = wallpaper.GetMonitorDevicePathCount();
            for (uint index = 0; index < count; index++)
            {
                var id = wallpaper.GetMonitorDevicePathAt(index);
                // Monitors seen earlier but not connected now have no rectangle.
                if (wallpaper.GetMonitorRECT(id, out var rect) != 0)
                {
                    continue;
                }
                var bounds = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
                if (!bounds.HasArea || monitors.All(monitor => monitor.Bounds != bounds))
                {
                    continue;
                }
                try
                {
                    var path = wallpaper.GetWallpaper(id);
                    result.Add((bounds, Create(path, fit, bounds, monitors, background, blur)));
                }
                catch (Exception ex) when (IsWallpaperError(ex) && ex is not OutOfMemoryException)
                {
                    // One unreadable monitor image should not discard the other monitors' colours.
                    RuntimeDiagnostics.RecordDetail("Frost", $"壁纸读取失败：{ex.GetType().Name}");
                }
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(wallpaper);
        }
        return result;
    }

    private static List<(PixelRect, WallpaperFrost)> Load(IReadOnlyList<MonitorSnapshot> monitors, string path, bool blur) =>
        monitors.Select(monitor => (monitor.Bounds, Create(path, WallpaperFit.Fill, monitor.Bounds, monitors, (0, 0, 0), blur))).ToList();

    private static WallpaperFrost Create(
        string? path,
        WallpaperFit fit,
        PixelRect bounds,
        IReadOnlyList<MonitorSnapshot> monitors,
        (byte, byte, byte) background,
        bool blur)
    {
        double left = monitors.Min(monitor => monitor.Bounds.Left), top = monitors.Min(monitor => monitor.Bounds.Top);
        double right = monitors.Max(monitor => monitor.Bounds.Right), bottom = monitors.Max(monitor => monitor.Bounds.Bottom);
        var canvas = (left - bounds.Left, top - bounds.Top, right - left, bottom - top);
        if (string.IsNullOrWhiteSpace(path))
        {
            // A solid colour desktop.
            return WallpaperFrost.Create(null, 0, 0, 1d, fit, bounds.Width, bounds.Height, canvas, background, blur);
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var probe = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int fullWidth = probe.PixelWidth, fullHeight = probe.PixelHeight;
        // Decode close to the size that is blurred; the decoder averages pixels away properly.
        var target = fit == WallpaperFit.Span ? (Width: canvas.Item3, Height: canvas.Item4) : (Width: bounds.Width, Height: bounds.Height);
        var reduction = blur ? WallpaperFrost.Reduction : WallpaperFrost.InkReduction;
        var scale = fit is WallpaperFit.Center or WallpaperFit.Tile
            ? 1d / reduction
            : Math.Max(target.Width / fullWidth, target.Height / fullHeight) / reduction;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (scale < 1d)
        {
            image.DecodePixelWidth = Math.Max(1, (int)Math.Ceiling(fullWidth * scale));
        }
        image.StreamSource = stream;
        image.EndInit();
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0d);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return WallpaperFrost.Create(pixels, converted.PixelWidth, converted.PixelHeight,
            converted.PixelWidth / (double)fullWidth, fit, bounds.Width, bounds.Height, canvas, background, blur);
    }

    /// <summary>
    /// Whether another program draws the wallpaper: a visible window of neither Explorer nor BingLan,
    /// inside the desktop's own windows and covering at least half a monitor.
    /// </summary>
    internal static bool HasLiveWallpaper()
    {
        var shell = DockNativeMethods.GetShellWindow();
        NativeMethods.GetWindowThreadProcessId(shell, out var shellProcess);
        var roots = new List<nint> { shell };
        for (nint worker = 0; (worker = NativeMethods.FindWindowExW(0, worker, "WorkerW", null)) != 0;)
        {
            roots.Add(worker);
        }
        var smallest = MonitorCatalog.GetAll().Select(monitor => (long)monitor.Bounds.Width * monitor.Bounds.Height).DefaultIfEmpty(0).Min();
        var found = false;
        foreach (var root in roots.Where(root => root != 0))
        {
            EnumChildWindows(root, (window, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(window, out var process);
                if (process != 0 && process != shellProcess && process != Environment.ProcessId
                    && NativeMethods.IsWindowVisible(window)
                    && GetWindowRect(window, out var rect)
                    && (long)(rect.Right - rect.Left) * (rect.Bottom - rect.Top) * 2 >= smallest)
                {
                    found = true;
                }
                return !found;
            }, 0);
            if (found)
            {
                break;
            }
        }
        return found;
    }

    private static bool TransparencyEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("EnableTransparency") is not int value || value != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool EnumChildProc(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumChildProc callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle key, bool watchSubtree, int filter, SafeWaitHandle changed, bool asynchronous);

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaper;

    // Only the members up to GetBackgroundColor and GetPosition are used; the order must match shobjidl_core.h.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor);

        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint index);

        uint GetMonitorDevicePathCount();

        [PreserveSig]
        int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out NativeRect rect);

        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
    }
}

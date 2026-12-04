using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Tray;

internal readonly record struct TrayMenuAnchor(Rect Bounds, double Scale, bool PreferAbove = false);

internal static class TrayContextMenuPlacement
{
    private const int GwlStyle = -16, GwlExStyle = -20;
    private const long WsPopup = 0x80000000L, WsChild = 0x40000000L, WsCaption = 0x00C00000L,
        WsThickFrame = 0x00040000L, WsMinimizeBox = 0x00020000L, WsMaximizeBox = 0x00010000L,
        WsExToolWindow = 0x00000080L, WsExTopmost = 0x00000008L,
        WsExAppWindow = 0x00040000L, WsExNoRedirectionBitmap = 0x00200000L;
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010,
        SwpAsyncWindowPos = 0x4000, MonitorDefaultToNearest = 2, ProcessQueryLimitedInformation = 0x1000,
        GwOwner = 4;
    private static long _requestVersion;
    private static long _trackedMenu;

    internal static void CancelPending()
    {
        Interlocked.Increment(ref _requestVersion);
        Interlocked.Exchange(ref _trackedMenu, 0);
    }

    internal static void ClearTrackedMenu() => Interlocked.Exchange(ref _trackedMenu, 0);

    /// <summary>
    /// Politely cancels a previously tracked tray menu (via WM_CANCELMODE) before the user
    /// invokes another tray icon so two menus never stack on top of each other.
    /// </summary>
    internal static void DismissTrackedMenu()
    {
        var previous = (nint)Interlocked.Exchange(ref _trackedMenu, 0);
        if (previous == 0 || !IsWindow(previous) || !Native.IsWindowVisible(previous)) return;
        const uint wmCancelMode = 0x001F;
        if (Native.ClassName(previous) == "#32768")
        {
            var thread = Native.GetWindowThreadProcessId(previous, out _);
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (thread != 0 && GetGUIThreadInfo(thread, ref info) && info.MenuOwner != 0)
            {
                PostMessageW(info.MenuOwner, wmCancelMode, 0, 0);
            }
        }
        PostMessageW(previous, wmCancelMode, 0, 0);
    }

    /// <summary>True while the specific menu window opened by the latest tray context click is still visible.</summary>
    internal static bool IsTrackedMenuOpen()
    {
        var menu = Interlocked.Read(ref _trackedMenu);
        if (menu == 0) return false;
        if (IsWindow((nint)menu) && Native.IsWindowVisible((nint)menu) && !Interop.NativeMethods.IsWindowCloaked((nint)menu))
            return true;
        Interlocked.CompareExchange(ref _trackedMenu, 0, menu);
        return false;
    }

    private static void SetTrackedMenu(nint menu)
    {
        if (menu != 0) Interlocked.Exchange(ref _trackedMenu, menu);
    }

    /// <summary>
    /// Keeps the tray panel directly below the tracked topmost context menu so a vendor menu
    /// that refuses external relocation (such as 360) stays completely visible above the panel.
    /// </summary>
    internal static void KeepBelowTrackedMenu(nint window)
    {
        var menu = Interlocked.Read(ref _trackedMenu);
        if (window == 0 || menu == 0 || window == menu) return;
        if (!IsWindow((nint)menu) || !Native.IsWindowVisible((nint)menu) || Interop.NativeMethods.IsWindowCloaked((nint)menu))
            return;
        if (((long)GetWindowLongPtrW((nint)menu, GwlExStyle) & WsExTopmost) == 0) return;
        SetWindowPos(window, (nint)menu, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
    }
    internal static Point Place(Rect tile, Size menu, Rect workArea, double gap, bool preferAbove = false)
    {
        Point Clamp(Point point) => new(
            Math.Clamp(point.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - menu.Width)),
            Math.Clamp(point.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - menu.Height)));
        var below = tile.Bottom + gap;
        var above = tile.Top - gap - menu.Height;
        foreach (var y in preferAbove ? new[] { above, below } : new[] { below, above })
            if (y >= workArea.Top && y + menu.Height <= workArea.Bottom) return Clamp(new Point(tile.Left, y));
        var right = tile.Right + gap;
        var left = tile.Left - gap - menu.Width;
        if (right >= workArea.Left && right + menu.Width <= workArea.Right) return Clamp(new Point(right, tile.Top));
        if (left >= workArea.Left && left + menu.Width <= workArea.Right) return Clamp(new Point(left, tile.Top));

        // Four bounded candidates also cover menus larger than the available work area.
        // When overlap is unavoidable, preserve as much of the source tile as possible.
        var candidates = new[] { new Point(tile.Left, below), new Point(tile.Left, above),
            new Point(right, tile.Top), new Point(left, tile.Top) }.Select(Clamp);
        return candidates.OrderBy(point =>
        {
            var overlap = Rect.Intersect(tile, new Rect(point, menu));
            return overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
        }).ThenBy(point => (point - tile.TopLeft).LengthSquared).First();
    }

    internal static async Task<string> InvokeAsync(TrayContextMenuOwner? owner, TrayMenuAnchor? anchor,
        Func<string> invoke, CancellationToken cancellation)
    {
        var version = Interlocked.Increment(ref _requestVersion);
        cancellation.ThrowIfCancellationRequested();
        if (anchor is null) return invoke();
        if (owner is { Window: 0, ProcessId: 0, ObservationExecutablePath: { } observationPath }
            && TrayIconArtwork.IsGuidMenuObservationIdentity(observationPath, owner.ObservationIconGuid)
            && TrayIconArtwork.IsCurrentGuidMenuObservation(owner))
            return await InvokeObservationAsync(owner, anchor.Value, version, invoke, cancellation).ConfigureAwait(false);
        if (owner is null || !IsCurrent(owner))
        {
            // GUID-only tray registrations (such as a second WeChat instance, WeCom, or
            // vendor helper icons) may not expose a resolvable callback window. Snapshot
            // visible top-level windows before invoking, then place and track only newly
            // appearing menu-shaped popups.
            var beforeTopLevel = VisibleTopLevelWindows();
            var unclaimedResult = invoke();
            if (unclaimedResult != "context-requested") return unclaimedResult;
            return await WatchUnclaimedMenuAsync(anchor.Value, beforeTopLevel, version, cancellation).ConfigureAwait(false)
                ? "context-opened" : "context-unconfirmed";
        }
        var existingMenus = MenuWindows(owner);
        if (existingMenus.Count != 0)
        {
            // A vendor menu that ignored WM_CANCELMODE is still on screen; keep tracking it
            // so the tray panel stays open beneath it instead of closing on focus loss.
            SetTrackedMenu(existingMenus[0]);
            var existing = invoke();
            return existing == "context-requested"
                ? (IsTrackedMenuOpen() ? "context-opened" : "context-unconfirmed")
                : existing;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(TrayReader.OperationTimeout);
        var ownerPath = ReadProcessPath(owner.ProcessId);
        var before = VisibleWindowsOf(owner.ProcessId, ownerPath);
        long invokeCompletedTick = 0;
        var watch = WatchAsync(owner, ownerPath, anchor.Value, before, () => Volatile.Read(ref invokeCompletedTick), version, stop.Token);
        try
        {
            var result = invoke();
            if (result != "context-requested") return result;
            Volatile.Write(ref invokeCompletedTick, Environment.TickCount64);
            stop.CancelAfter(TimeSpan.FromMilliseconds(1200));
            var placedMenu = await watch.ConfigureAwait(false);
            if (placedMenu != 0)
            {
                SetTrackedMenu(placedMenu);
                return "context-opened";
            }

            // Final pass strictly scoped to the verified owning process/executable in case a
            // vendor popup finished rendering right at the watch boundary.
            if (!owner.StandardMenusOnly && Volatile.Read(ref _requestVersion) == version)
            {
                var genericMenu = TryPlaceGenericMenu(owner, ownerPath, anchor.Value, before, version);
                if (genericMenu != 0)
                {
                    SetTrackedMenu(genericMenu);
                    return "context-opened";
                }

                // Some vendor menus refuse external moves (e.g. 360). Track the newly opened
                // menu so the tray panel yields Z-order below it instead of clipping it.
                var unmovablePopup = FindNewPopupOf(owner.ProcessId, ownerPath, before, anchor.Value.Scale);
                if (unmovablePopup != 0)
                {
                    SetTrackedMenu(unmovablePopup);
                    return "context-opened";
                }
            }
            return "context-unconfirmed";
        }
        finally
        {
            stop.Cancel();
            await watch.ConfigureAwait(false);
        }
    }

    private static async Task<string> InvokeObservationAsync(TrayContextMenuOwner owner, TrayMenuAnchor anchor,
        long version, Func<string> invoke, CancellationToken cancellation)
    {
        var existing = new HashSet<nint>();
        Native.EnumWindows((window, _) =>
        {
            if (IsObservationProcessWindow(window, owner.ObservationExecutablePath!)) existing.Add(window);
            return true;
        }, 0);
        cancellation.ThrowIfCancellationRequested();
        var result = invoke();
        if (result != "context-requested") return result;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            while (!stop.IsCancellationRequested && Volatile.Read(ref _requestVersion) == version)
            {
                var window = GetForegroundWindow();
                if (!existing.Contains(window) && IsObservationWindow(window, owner.ObservationExecutablePath!))
                {
                    var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
                    try
                    {
                        var tile = ScreenRect.From(anchor.Bounds);
                        var monitor = MonitorFromRect(ref tile, MonitorDefaultToNearest);
                        var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                        if (GetWindowRect(window, out var bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top
                            && GetMonitorInfoW(monitor, ref screen)
                            && GetForegroundWindow() == window && !stop.IsCancellationRequested
                            && Volatile.Read(ref _requestVersion) == version
                            && IsObservationMenuPosition(anchor.Bounds, bounds.ToRect(), screen.WorkArea.ToRect(), anchor.Scale)
                            && TrayIconArtwork.IsCurrentGuidMenuObservation(owner)
                            && IsObservationWindow(window, owner.ObservationExecutablePath!)
                            && GetForegroundWindow() == window && !stop.IsCancellationRequested
                            && Volatile.Read(ref _requestVersion) == version)
                        {
                            SetTrackedMenu(window);
                            return "context-opened";
                        }
                    }
                    finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
                }
                await Task.Delay(10, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return "context-unconfirmed";
    }

    private static bool IsObservationProcessWindow(nint window, string executablePath) => window != 0
        && Native.IsWindowVisible(window) && Native.ClassName(window) == "Chrome_WidgetWin_1"
        && Native.GetWindowThreadProcessId(window, out var processId) != 0
        && string.Equals(ReadProcessPath(processId), executablePath, StringComparison.OrdinalIgnoreCase);

    private static bool IsObservationWindow(nint window, string executablePath) =>
        IsObservationProcessWindow(window, executablePath)
        && IsObservationPopup(Native.ClassName(window), GetWindowLongPtrW(window, GwlStyle), GetWindowLongPtrW(window, GwlExStyle));

    internal static bool IsObservationPopup(string className, long style, long extendedStyle)
    {
        const long requiredExtendedStyle = WsExToolWindow | WsExTopmost | WsExNoRedirectionBitmap;
        return className == "Chrome_WidgetWin_1" && (style & WsPopup) != 0
            && (style & (WsChild | WsCaption | WsThickFrame)) == 0
            && (extendedStyle & requiredExtendedStyle) == requiredExtendedStyle
            && (extendedStyle & WsExAppWindow) == 0;
    }

    internal static bool IsObservationMenuPosition(Rect tile, Rect menu, Rect workArea, double scale)
    {
        if (tile.IsEmpty || tile.Width <= 0 || tile.Height <= 0 || !double.IsFinite(scale) || scale <= 0) return false;
        // The verified Chrome popup includes a transparent shadow: at 150% its
        // HWND corner is 8 physical pixels outside the tile. Allow at most 8 DIPs.
        tile.Inflate(8 * scale, 8 * scale);
        return IsNativeMenuPosition(tile, menu, workArea);
    }

    private static async Task<nint> WatchAsync(
        TrayContextMenuOwner owner,
        string? ownerPath,
        TrayMenuAnchor anchor,
        HashSet<nint> before,
        Func<long> readInvokeCompletedTick,
        long version,
        CancellationToken cancellation)
    {
        // A single new root is eligible during this request. Multiple roots can be submenus.
        nint observedMenu = 0;
        Size? movedSize = null;
        try
        {
            while (!cancellation.IsCancellationRequested && Volatile.Read(ref _requestVersion) == version && IsCurrent(owner))
            {
                var menus = MenuWindows(owner);
                if (menus.Count > 1 || (menus.Count == 0 && observedMenu != 0)) return 0;
                if (menus is [var menu])
                {
                    if (observedMenu != 0 && observedMenu != menu) return 0;
                    observedMenu = menu;
                    var thread = Native.GetWindowThreadProcessId(menu, out var processId);
                    if (processId != owner.ProcessId) return 0;
                    if (!CanPlace(menu, thread, owner))
                    {
                        await Task.Delay(10, cancellation).ConfigureAwait(false);
                        continue;
                    }
                    var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
                    try
                    {
                        if (GetWindowRect(menu, out var bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
                        {
                            var tile = ScreenRect.From(anchor.Bounds);
                            var monitor = MonitorFromRect(ref tile, MonitorDefaultToNearest);
                            var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                            if (!GetMonitorInfoW(monitor, ref screen) || !IsCurrent(owner) || cancellation.IsCancellationRequested
                                || Volatile.Read(ref _requestVersion) != version || !Native.IsWindowVisible(menu)
                                || Native.GetWindowThreadProcessId(menu, out var currentPid) != thread || currentPid != owner.ProcessId
                                || !CanPlace(menu, thread, owner)) return 0;
                            var size = new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                            var position = Place(anchor.Bounds, size, screen.WorkArea.ToRect(), 4 * anchor.Scale, anchor.PreferAbove);
                            var x = (int)Math.Round(position.X);
                            var y = (int)Math.Round(position.Y);
                            // A popup that rounds through logical pixels can settle one physical
                            // pixel away at fractional DPI (observed on both Qt versions at 175%).
                            if (Math.Abs(bounds.Left - x) <= 1 && Math.Abs(bounds.Top - y) <= 1) return menu;
                            // A cross-monitor DPI change can resize the popup after its first move.
                            if (size != movedSize)
                            {
                                if (!SetWindowPos(menu, 0, x, y, 0, 0, SwpNoSize | SwpNoZOrder
                                    | SwpNoActivate | SwpAsyncWindowPos))
                                    return IsNativeMenuPosition(anchor.Bounds, bounds.ToRect(), screen.WorkArea.ToRect()) ? menu : 0;
                                movedSize = size;
                            }
                            else if (IsNativeMenuPosition(anchor.Bounds, bounds.ToRect(), screen.WorkArea.ToRect()))
                            {
                                // An elevated app can retain its own click-anchored menu
                                // after the requested move. Its confirmed native position is usable.
                                return menu;
                            }
                        }
                    }
                    finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
                }
                else if (!owner.StandardMenusOnly && observedMenu == 0)
                {
                    var invokeDone = readInvokeCompletedTick();
                    if (invokeDone != 0 && Environment.TickCount64 - invokeDone >= 60)
                    {
                        var genericMenu = TryPlaceGenericMenu(owner, ownerPath, anchor, before, version);
                        if (genericMenu != 0)
                        {
                            return genericMenu;
                        }
                    }
                }
                await Task.Delay(10, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        return 0;
    }

    private static bool CanPlace(nint menu, uint thread, TrayContextMenuOwner owner)
    {
        var className = Native.ClassName(menu);
        if (!AllowsMenuClass(owner, className)) return false;
        if (className == "#32768")
        {
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            return GetGUIThreadInfo(thread, ref info) && MatchesStandardMenuOwner(owner, info.MenuOwner);
        }
        // Custom tray popups can have no owner HWND or UIA Menu role. Only the
        // foreground tool popup from the live registered process is eligible.
        if (GetForegroundWindow() != menu || ((long)GetWindowLongPtrW(menu, GwlExStyle) & WsExToolWindow) == 0)
            return false;
        if (IsQtPopup(className)) return true;
        if (!IsKnownAppPopupClass(className) || ((long)GetWindowLongPtrW(menu, GwlStyle) & WsPopup) == 0)
            return false;
        var popupOwner = GetWindow(menu, GwOwner);
        var popupOwnerPid = 0u;
        if (popupOwner != 0) Native.GetWindowThreadProcessId(popupOwner, out popupOwnerPid);
        return MatchesKnownAppPopupOwner(className, owner.ProcessId, popupOwnerPid)
            && MatchesKnownAppProcess(className, owner.ProcessId);
    }

    internal static bool AllowsMenuClass(TrayContextMenuOwner owner, string className) =>
        className == "#32768" || (!owner.StandardMenusOnly && (IsQtPopup(className) || IsKnownAppPopupClass(className)));

    internal static bool MatchesStandardMenuOwner(TrayContextMenuOwner owner, nint menuOwner) =>
        owner.Window != 0 && menuOwner == owner.Window;

    internal static bool IsNativeMenuPosition(Rect tile, Rect menu, Rect workArea) =>
        !tile.IsEmpty && tile.Width > 0 && tile.Height > 0 && !menu.IsEmpty && menu.Width > 0 && menu.Height > 0
        && workArea.Contains(menu)
        && (tile.Contains(menu.TopLeft) || tile.Contains(menu.TopRight)
            || tile.Contains(menu.BottomLeft) || tile.Contains(menu.BottomRight));

    private static bool IsKnownAppPopupClass(string className) =>
        className is "OneDriveReactNativeWin32WindowClass" or "LenovoTrayMenuV2" or "MenuWnd";

    internal static bool IsKnownAppPopup(string className, string executablePath) => className switch
    {
        "OneDriveReactNativeWin32WindowClass" => Path.GetFileName(executablePath).Equals("OneDrive.exe", StringComparison.OrdinalIgnoreCase),
        "LenovoTrayMenuV2" => Path.GetFileName(executablePath).Equals("LenovoTray.exe", StringComparison.OrdinalIgnoreCase),
        "MenuWnd" => Path.GetFileName(executablePath).Equals("cloudmusic.exe", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    internal static bool MatchesKnownAppPopupOwner(string className, uint expectedPid, uint popupOwnerPid) =>
        className != "MenuWnd" || (expectedPid != 0 && popupOwnerPid == expectedPid);

    private static bool MatchesKnownAppProcess(string className, uint processId)
        => ReadProcessPath(processId) is { } path && IsKnownAppPopup(className, path);

    private static string? ReadProcessPath(uint processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        var path = new StringBuilder(32768);
        var length = (uint)path.Capacity;
        return !process.IsInvalid && QueryFullProcessImageNameW(process, 0, path, ref length) ? path.ToString() : null;
    }

    internal static bool IsQtPopup(string className)
    {
        const string suffix = "QWindowPopupSaveBits";
        if (!className.StartsWith("Qt", StringComparison.Ordinal) || !className.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        var version = className.AsSpan(2, className.Length - 2 - suffix.Length);
        return !version.IsEmpty && !version.ContainsAnyExceptInRange('0', '9');
    }

    private static bool MatchesOwnerProcess(uint candidatePid, uint expectedPid, string? expectedExecutablePath) =>
        candidatePid != 0
        && (candidatePid == expectedPid
            || (!string.IsNullOrEmpty(expectedExecutablePath)
                && string.Equals(ReadProcessPath(candidatePid), expectedExecutablePath, StringComparison.OrdinalIgnoreCase)));

    private static HashSet<nint> VisibleWindowsOf(uint processId, string? executablePath)
    {
        var windows = new HashSet<nint>();
        Native.EnumWindows((window, _) =>
        {
            if (Native.IsWindowVisible(window)
                && !Interop.NativeMethods.IsWindowCloaked(window)
                && Native.GetWindowThreadProcessId(window, out var processIdOfWindow) != 0
                && MatchesOwnerProcess(processIdOfWindow, processId, executablePath))
            {
                windows.Add(window);
            }
            return true;
        }, 0);
        return windows;
    }

    private static nint TryPlaceGenericMenu(
        TrayContextMenuOwner owner,
        string? ownerPath,
        TrayMenuAnchor anchor,
        HashSet<nint> before,
        long version)
    {
        if (!IsCurrent(owner)) return 0;
        var candidate = FindNewPopupOf(owner.ProcessId, ownerPath, before, anchor.Scale);
        if (candidate == 0) return 0;
        var candidateThread = Native.GetWindowThreadProcessId(candidate, out var candidatePid);
        var candidateClass = Native.ClassName(candidate);
        if (candidateThread == 0 || candidatePid == 0 || string.IsNullOrEmpty(candidateClass)) return 0;
        if (!PlaceGenericMenu(candidate, anchor)) return 0;
        _ = TrackGenericMenuAsync(candidate, candidatePid, candidateThread, candidateClass, anchor, version);
        return candidate;
    }

    private static async Task TrackGenericMenuAsync(
        nint menu,
        uint expectedProcessId,
        uint expectedThreadId,
        string expectedClassName,
        TrayMenuAnchor anchor,
        long version)
    {
        try
        {
            for (var attempt = 0; attempt < 32; attempt++)
            {
                await Task.Delay(25).ConfigureAwait(false);
                if (Volatile.Read(ref _requestVersion) != version) return;
                if (menu == 0
                    || !IsWindow(menu)
                    || !Native.IsWindowVisible(menu)
                    || Interop.NativeMethods.IsWindowCloaked(menu)
                    || Native.GetWindowThreadProcessId(menu, out var currentProcessId) != expectedThreadId
                    || currentProcessId != expectedProcessId
                    || !string.Equals(Native.ClassName(menu), expectedClassName, StringComparison.Ordinal))
                    return;
                PlaceGenericMenu(menu, anchor);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A closing menu invalidates the handle; nothing left to track.
        }
    }

    private static bool PlaceGenericMenu(nint menu, TrayMenuAnchor anchor)
    {
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            if (!GetWindowRect(menu, out var bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
                return false;
            var tile = ScreenRect.From(anchor.Bounds);
            var monitor = MonitorFromRect(ref tile, MonitorDefaultToNearest);
            var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref screen)) return false;
            var size = new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            var position = Place(anchor.Bounds, size, screen.WorkArea.ToRect(), 4 * anchor.Scale, anchor.PreferAbove);
            var x = (int)Math.Round(position.X);
            var y = (int)Math.Round(position.Y);
            if (Math.Abs(bounds.Left - x) <= 1 && Math.Abs(bounds.Top - y) <= 1) return true;
            return SetWindowPos(menu, 0, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpAsyncWindowPos);
        }
        finally
        {
            if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi);
        }
    }

    private static nint FindNewPopupOf(uint processId, string? executablePath, HashSet<nint> before, double dpiScale)
    {
        nint found = 0;
        Native.EnumWindows((window, _) =>
        {
            if (before.Contains(window)
                || !Native.IsWindowVisible(window)
                || Interop.NativeMethods.IsWindowCloaked(window)
                || Native.GetWindowThreadProcessId(window, out var ownerId) == 0
                || !MatchesOwnerProcess(ownerId, processId, executablePath)
                || !IsMenuShapedPopup(window, dpiScale))
            {
                return true;
            }
            found = window;
            return false;
        }, 0);
        return found;
    }

    private static bool IsMenuShapedPopup(nint window, double dpiScale)
    {
        var className = Native.ClassName(window);
        var style = (long)GetWindowLongPtrW(window, GwlStyle);
        var extendedStyle = (long)GetWindowLongPtrW(window, GwlExStyle);
        if (!GetWindowRect(window, out var bounds)) return false;
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        var monitor = MonitorFromRect(ref bounds, MonitorDefaultToNearest);
        var screen = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref screen)) return false;
        return IsMenuShapedPopupMetrics(
            className,
            style,
            extendedStyle,
            hasOwner: GetWindow(window, GwOwner) != 0,
            width,
            height,
            screen.WorkArea.Right - screen.WorkArea.Left,
            screen.WorkArea.Bottom - screen.WorkArea.Top,
            dpiScale);
    }

    internal static bool IsMenuShapedPopupMetrics(
        string className,
        long style,
        long extendedStyle,
        bool hasOwner,
        int width,
        int height,
        int workAreaWidth,
        int workAreaHeight,
        double dpiScale)
    {
        if ((style & WsChild) != 0 || (extendedStyle & WsExAppWindow) != 0) return false;
        // Tooltips, drag images and IME helper windows are popup-shaped but are not context menus.
        if (className is "tooltips_class32" or "sysdragimage" or "ForegroundHitTestWindow" or "IME" or "MSCTFIME UI")
            return false;
        if (width < 60 || height < 24 || workAreaWidth <= 0 || workAreaHeight <= 0) return false;
        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1d;
        var hasPopupRole = (style & WsPopup) != 0
            || hasOwner
            || (extendedStyle & (WsExToolWindow | WsExTopmost)) != 0;
        if (!hasPopupRole) return false;

        // Electron/Chromium frameless tray menus (e.g. QQ Chrome_WidgetWin_1) often keep
        // WS_THICKFRAME / WS_MINIMIZEBOX / WS_MAXIMIZEBOX for DWM shadows while hiding the frame.
        // Restrict them to narrow menu-shaped popups without WS_EX_APPWINDOW.
        if (className is "Chrome_WidgetWin_1" or "Chrome_WidgetWin_0")
        {
            return width <= Math.Min(560d * scale, workAreaWidth * 0.35)
                && height <= workAreaHeight * 0.9;
        }

        if ((style & (WsThickFrame | WsMinimizeBox | WsMaximizeBox)) != 0) return false;
        return width <= workAreaWidth * 0.65 && height <= workAreaHeight * 0.9;
    }

    private static bool IsCurrent(TrayContextMenuOwner owner) => owner.Window != 0 && owner.ProcessId != 0
        && Native.GetWindowThreadProcessId(owner.Window, out var processId) != 0 && processId == owner.ProcessId;

    private static HashSet<nint> VisibleTopLevelWindows()
    {
        var windows = new HashSet<nint>();
        Native.EnumWindows((window, _) =>
        {
            if (Native.IsWindowVisible(window)) windows.Add(window);
            return true;
        }, 0);
        return windows;
    }

    /// <summary>
    /// Waits briefly for the menu of a tray icon that cannot be resolved to an owning process,
    /// places newly created menu-shaped popups under the tile, and tracks them so the tray panel
    /// yields beneath the menu until dismissal.
    /// </summary>
    private static async Task<bool> WatchUnclaimedMenuAsync(TrayMenuAnchor anchor, HashSet<nint> before,
        long version, CancellationToken cancellation)
    {
        var ownProcess = (uint)Environment.ProcessId;
        var handled = new HashSet<nint>();
        uint claimedProcessId = 0;
        var placedAny = false;
        var quietPasses = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            while (!stop.IsCancellationRequested && Volatile.Read(ref _requestVersion) == version)
            {
                var candidates = new List<(nint Window, uint ProcessId, uint ThreadId, string ClassName)>();
                Native.EnumWindows((window, _) =>
                {
                    var threadId = Native.GetWindowThreadProcessId(window, out var processId);
                    if (before.Contains(window)
                        || handled.Contains(window)
                        || !Native.IsWindowVisible(window)
                        || Interop.NativeMethods.IsWindowCloaked(window)
                        || threadId == 0
                        || processId == 0
                        || processId == ownProcess
                        || (claimedProcessId != 0 && processId != claimedProcessId)
                        || !IsLikelyUnclaimedContextMenu(window, anchor.Scale))
                    {
                        return true;
                    }
                    var className = Native.ClassName(window);
                    if (string.IsNullOrEmpty(className))
                    {
                        return true;
                    }
                    candidates.Add((window, processId, threadId, className));
                    return true;
                }, 0);

                // If unrelated processes open popups in the exact same tick before any process is claimed,
                // refuse to guess which window belongs to the clicked icon.
                if (claimedProcessId == 0 && candidates.Count > 1)
                {
                    var firstPid = candidates[0].ProcessId;
                    if (candidates.Any(c => c.ProcessId != firstPid))
                    {
                        foreach (var ambiguous in candidates)
                        {
                            handled.Add(ambiguous.Window);
                        }
                        candidates.Clear();
                    }
                }

                var placedThisPass = false;
                foreach (var candidate in candidates)
                {
                    handled.Add(candidate.Window);
                    if (!PlaceGenericMenu(candidate.Window, anchor))
                    {
                        continue;
                    }
                    claimedProcessId = candidate.ProcessId;
                    SetTrackedMenu(candidate.Window);
                    _ = TrackGenericMenuAsync(
                        candidate.Window,
                        candidate.ProcessId,
                        candidate.ThreadId,
                        candidate.ClassName,
                        anchor,
                        version);
                    placedThisPass = true;
                }

                if (placedThisPass)
                {
                    placedAny = true;
                    quietPasses = 0;
                    await Task.Delay(30, stop.Token).ConfigureAwait(false);
                    continue;
                }

                if (placedAny)
                {
                    // Observe one quiet 120ms pass after placing a popup so dual-instance apps
                    // that spawn a helper popup right before the real menu are still caught.
                    if (quietPasses >= 1) return true;
                    quietPasses++;
                    await Task.Delay(120, stop.Token).ConfigureAwait(false);
                    continue;
                }

                await Task.Delay(20, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return placedAny;
    }

    private static bool IsLikelyUnclaimedContextMenu(nint window, double dpiScale)
    {
        if (!IsMenuShapedPopup(window, dpiScale))
        {
            return false;
        }

        var style = (long)GetWindowLongPtrW(window, GwlStyle);
        if ((style & WsCaption) != 0)
        {
            return false;
        }

        var extendedStyle = (long)GetWindowLongPtrW(window, GwlExStyle);
        return Native.ClassName(window) == "#32768"
            || (extendedStyle & (WsExTopmost | WsExToolWindow)) != 0
            || (style & WsPopup) != 0;
    }

    private static List<nint> MenuWindows(TrayContextMenuOwner owner)
    {
        var menus = new List<nint>();
        Native.EnumWindows((window, _) =>
        {
            var thread = Native.GetWindowThreadProcessId(window, out var pid);
            if (thread != 0 && pid == owner.ProcessId && Native.IsWindowVisible(window))
            {
                var className = Native.ClassName(window);
                if (!AllowsMenuClass(owner, className) || (owner.StandardMenusOnly && !CanPlace(window, thread, owner)))
                    return true;
                // Owned decorations such as Lenovo's PerryShadowWnd stay attached to
                // their application menu; they are not independent menu roots.
                if (className == "#32768" || IsQtPopup(className)
                    || (IsKnownAppPopupClass(className) && MatchesKnownAppProcess(className, owner.ProcessId))) menus.Add(window);
            }
            return menus.Count < 2;
        }, 0);
        return menus;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenRect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly Rect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
        internal static ScreenRect From(Rect rect) => new()
            { Left = (int)Math.Floor(rect.Left), Top = (int)Math.Floor(rect.Top), Right = (int)Math.Ceiling(rect.Right), Bottom = (int)Math.Ceiling(rect.Bottom) };
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { internal uint Size; internal ScreenRect Monitor, WorkArea; internal uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal ScreenRect CaretRect;
    }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out ScreenRect rect);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref ScreenRect rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
}

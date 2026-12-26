using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Windows;
using Accessibility;
using BingLan.App.Interop;
using BingLan.Core.TopBar;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Tray;

internal static class TrayAccessibleIcons
{
    private const uint ClientObject = 0xFFFFFFFC;
    private const int Self = 0;
    private const int PushButtonRole = 0x2B;
    private const int MenuItemRole = 0x0C;
    private const int Unavailable = 0x1;
    private const string InputSiteClass = "Windows.UI.Input.InputSite.WindowClass";
    private static readonly Guid AccessibleInterface = new("618736E0-3C3D-11CF-810C-00AA00389B71");

    internal static TrayEntry[] Read(nint tray, uint explorerPid, out bool failed)
    {
        failed = false;
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            var registered = TrayIconArtwork.ReadRegisteredIcons();
            if (registered is null)
            {
                failed = true;
                return [];
            }
            if (registered.Length == 0) return [];
            if (!GetWindowRect(tray, out var frame))
            {
                failed = true;
                return [];
            }
            var inFrame = registered.Where(icon => frame.Contains(Center(icon.Bounds))).ToArray();
            if (inFrame.Length == 0) return [];
            var chevronBounds = ToIconBounds(Taskbar.TrayOverflowController.TryReadChevronBounds(explorerPid));
            var candidates = TrayAccessibleFilterRules.FilterExclusiveTaskbarCandidates(
                    inFrame, icon => ToIconBounds(icon.Bounds), chevronBounds)
                .OrderBy(icon => icon.Bounds.Top).ThenBy(icon => icon.Bounds.Left).Take(128).ToArray();
            // No exclusive registered taskbar tiles means this fallback has no applicable source.
            if (candidates.Length == 0) return [];
            if (!TryOpenClient(tray, explorerPid, out var client, out _))
            {
                failed = true;
                return [];
            }
            var allowUnavailable = !BingLan.App.Interop.DockNativeMethods.IsWindowEnabled(tray);
            try
            {
                return ReadCandidates(candidates, icon =>
                {
                    if (HitButton(client, icon.Bounds, allowUnavailable, chevronBounds, out var hitChevron) is not { } button)
                        return hitChevron ? SkipEntry : null;
                    try
                    {
                        var name = button.get_accName(Self) ?? "";
                        if (name.Length > 4096) name = name[..4096];
                        return new TrayEntry(icon.Key, name, "taskbar", explorerPid, null, icon);
                    }
                    finally { Marshal.ReleaseComObject(button); }
                }, out failed);
            }
            finally { Marshal.ReleaseComObject(client); }
        }
        catch (Exception exception) when (IsRecoverableAccessibilityFailure(exception))
        {
            failed = true;
            return [];
        }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    private static readonly TrayEntry SkipEntry = new("", "", "", 0, null);

    internal static TrayEntry[] ReadCandidates(IReadOnlyList<TrayRegisteredIcon> candidates,
        Func<TrayRegisteredIcon, TrayEntry?> read, out bool failed)
    {
        failed = false;
        var entries = new List<TrayEntry>();
        foreach (var icon in candidates)
        {
            try
            {
                var entry = read(icon);
                if (ReferenceEquals(entry, SkipEntry)) continue;
                if (entry is not null) entries.Add(entry);
                else failed = true;
            }
            catch (Exception exception) when (IsRecoverableAccessibilityFailure(exception)) { failed = true; }
        }
        return entries.ToArray();
    }

    internal static string Invoke(TrayRegisteredIcon registration, uint explorerPid, bool contextMenu,
        CancellationToken cancellation, Func<bool>? beforeInvoke = null)
    {
        var dpi = TrayIconArtwork.SetThreadDpiAwarenessContext(-4);
        try
        {
            if (cancellation.IsCancellationRequested || (registration.Owner != 0
                && (Native.GetWindowThreadProcessId(registration.Owner, out var ownerPid) == 0 || ownerPid != registration.ProcessId))
                || TrayIconArtwork.ReadRegisteredBounds(registration.Owner, registration.IconId, registration.IconGuid) is not { } bounds
                || (beforeInvoke is not null && !TrayIconArtwork.MatchBounds(bounds, registration.Bounds)))
                return "element-unavailable";
            var chevronBounds = ToIconBounds(Taskbar.TrayOverflowController.TryReadChevronBounds(explorerPid));
            if (chevronBounds is { HasArea: true } chevron
                && TrayAccessibleFilterRules.MatchesSameSlot(ToIconBounds(bounds), chevron))
            {
                return "element-unavailable";
            }
            if (!TryOpenClient(Native.FindWindowW("Shell_TrayWnd", null), explorerPid, out var client, out var input))
                return "element-unavailable";
            try
            {
                if (HitButton(client, bounds, allowUnavailable: false, chevronBounds, out _) is not { } button)
                    return "element-unavailable";
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (contextMenu)
                    {
                        var accessible = Marshal.GetIUnknownForObject(button);
                        try
                        {
                            var handle = cancellation.WaitHandle.SafeWaitHandle;
                            cancellation.ThrowIfCancellationRequested();
                            var result = BingLanTrayShowAccessibleContextMenu(accessible, input, explorerPid, handle);
                            return ContextMenuResult(result);
                        }
                        finally { Marshal.Release(accessible); }
                    }
                    if (beforeInvoke is not null && !beforeInvoke()) return "element-unavailable";
                    button.accDoDefaultAction(Self);
                    return "invoked";
                }
                finally { Marshal.ReleaseComObject(button); }
            }
            finally { Marshal.ReleaseComObject(client); }
        }
        catch (Exception exception) when (IsRecoverableAccessibilityFailure(exception)) { return "element-unavailable"; }
        finally { if (dpi != 0) TrayIconArtwork.SetThreadDpiAwarenessContext(dpi); }
    }

    internal static string ContextMenuResult(int result)
    {
        // TrayContextNative returns this private FACILITY_ITF code only before
        // ShowContextMenu. Provider failures after dispatch must never trigger a retry.
        const int inputDisabledBeforeContext = unchecked((int)0x8004B101);
        return result == inputDisabledBeforeContext ? "invoke-unavailable"
            : result >= 0 ? "context-requested" : $"context-error-0x{result:X8}";
    }

    // The toolbar exposes simple, one-based MSAA children even when its parent is
    // hidden. Match the live UIA slot before dispatching to the toolbar.
    internal static string InvokeClassicButton(nint toolbar, uint explorerPid, string name, Rect slot,
        bool contextMenu, CancellationToken token, Action? markIssued = null)
    {
        const string stale = "element-unavailable";
        if (token.IsCancellationRequested || slot.IsEmpty || slot.Width <= 0 || slot.Height <= 0
            || Native.GetWindowThreadProcessId(toolbar, out var pid) == 0 || pid != explorerPid
            || Native.ClassName(toolbar) != "ToolbarWindow32") return stale;
        var iid = AccessibleInterface;
        if (GetAccessibleClient(toolbar, ClientObject, ref iid, out var client) != 0 || client is null) return stale;
        object? hit = null;
        try
        {
            var point = Center(slot);
            hit = client.accHitTest((int)point.X, (int)point.Y);
            if (hit is not int child || child <= 0 || child > client.accChildCount
                || client.get_accRole(child) is not (PushButtonRole or MenuItemRole)
                || client.get_accState(child) is not int state || (state & Unavailable) != 0
                || client.get_accName(child) != name) return stale;
            client.accLocation(out var x, out var y, out var w, out var h, child);
            if (!TrayAccessibleFilterRules.MatchesSameSlot(ToIconBounds(slot), new TrayIconBounds(x, y, w, h))
                || Native.GetWindowThreadProcessId(toolbar, out pid) == 0 || pid != explorerPid) return stale;
            token.ThrowIfCancellationRequested();
            return ClassicClickResult(DockNativeMethods.RequestToolbarClick(toolbar, explorerPid,
                (int)point.X, (int)point.Y, contextMenu, markIssued), contextMenu);
        }
        finally
        {
            if (hit is not null && Marshal.IsComObject(hit)) Marshal.ReleaseComObject(hit);
            Marshal.ReleaseComObject(client);
        }
    }

    // A menu still needs independent confirmation from TrayContextMenuPlacement when
    // the app is processing the release. A slow press alone cannot open that menu.
    internal static string ClassicClickResult(ToolbarClickResult result, bool contextMenu) => result switch
    {
        ToolbarClickResult.Unavailable => "invoke-unavailable",
        ToolbarClickResult.PressPending => contextMenu ? "context-unconfirmed" : "invoke-pending",
        ToolbarClickResult.ReleasePending => contextMenu ? "context-requested" : "invoke-pending",
        _ => contextMenu ? "context-requested" : "invoked"
    };

    private static bool TryOpenClient(nint tray, uint explorerPid,
        [NotNullWhen(true)] out IAccessible? client, out nint inputSite)
    {
        client = null;
        inputSite = 0;
        if (tray == 0 || Native.GetWindowThreadProcessId(tray, out var pid) == 0 || pid != explorerPid)
            return false;
        nint input = 0;
        Native.EnumChildWindows(tray, (child, _) =>
        {
            if (Native.ClassName(child) != InputSiteClass
                || Native.GetWindowThreadProcessId(child, out var owner) == 0 || owner != explorerPid) return true;
            input = child;
            return false;
        }, 0);
        var iid = AccessibleInterface;
        if (input == 0 || GetAccessibleClient(input, ClientObject, ref iid, out var accessible) != 0 || accessible is null)
            return false;
        client = accessible;
        inputSite = input;
        return true;
    }

    private static IAccessible? HitButton(
        IAccessible client,
        Rect registered,
        bool allowUnavailable,
        TrayIconBounds? chevronBounds,
        out bool hitChevron)
    {
        hitChevron = false;
        if (chevronBounds is { HasArea: true } chevron
            && TrayAccessibleFilterRules.MatchesSameSlot(ToIconBounds(registered), chevron))
        {
            hitChevron = true;
            return null;
        }
        var center = Center(registered);
        object? hit = null;
        try
        {
            hit = client.accHitTest((int)center.X, (int)center.Y);
            // XAML may hit the button's image first. Only climb within the fragment to the real button.
            for (var depth = 0; depth < 3 && hit is IAccessible node; depth++)
            {
                if (node.get_accRole(Self) is int role && role == PushButtonRole)
                {
                    node.accLocation(out var x, out var y, out var width, out var height, Self);
                    if (width > 0 && height > 0 && TrayIconArtwork.MatchBounds(new Rect(x, y, width, height), registered)
                        && (allowUnavailable || (node.get_accState(Self) is int state && (state & Unavailable) == 0))
                        && !string.IsNullOrEmpty(node.get_accDefaultAction(Self)))
                    {
                        var buttonName = node.get_accName(Self);
                        if (TrayAccessibleFilterRules.IsOverflowChevronName(buttonName))
                        {
                            hitChevron = true;
                            return null;
                        }
                        hit = null;
                        return node;
                    }
                    return null;
                }
                var parent = node.accParent;
                Marshal.ReleaseComObject(node);
                hit = parent;
            }
            return null;
        }
        catch (Exception exception) when (IsRecoverableAccessibilityFailure(exception)) { return null; }
        finally { if (hit is not null && Marshal.IsComObject(hit)) Marshal.ReleaseComObject(hit); }
    }

    internal static TrayIconBounds ToIconBounds(Rect rect) =>
        rect.IsEmpty ? default : new TrayIconBounds(rect.Left, rect.Top, rect.Width, rect.Height);

    private static TrayIconBounds? ToIconBounds(Rect? rect) =>
        rect is { IsEmpty: false } value ? ToIconBounds(value) : null;

    private static Point Center(Rect bounds) => new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    internal static bool IsRecoverableAccessibilityFailure(Exception exception) => exception is COMException
        or ArgumentException or NotImplementedException or UnauthorizedAccessException or InvalidCastException
        or InvalidOperationException or InvalidComObjectException;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        internal int Left, Top, Right, Bottom;

        internal bool Contains(Point point) => point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WindowRect bounds);

    [DllImport("oleacc.dll", EntryPoint = "AccessibleObjectFromWindow")]
    private static extern int GetAccessibleClient(nint window, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);

    [DllImport("BingLan.TrayContextNative.dll", ExactSpelling = true)]
    private static extern int BingLanTrayShowAccessibleContextMenu(nint accessible, nint inputSite,
        uint expectedExplorerPid, SafeWaitHandle cancellationHandle);
}

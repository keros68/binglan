using System.Runtime.InteropServices;
using BingLan.App.Interop;

namespace BingLan.App.Taskbar;

/// <summary>
/// Covers the interval between Explorer showing a hidden taskbar and our next hide request.
/// Only plain taskbars qualify. An existing layered surface may use per-pixel alpha and cannot
/// safely be restored from GetLayeredWindowAttributes.
/// </summary>
internal static class TaskbarVisibilityMask
{
    private const long Bits = NativeMethods.WsExLayered | NativeMethods.WsExTransparent;
    // The marker lives on the actual HWND, survives host exit and disappears on HWND destruction.
    // It records that both bits were clear, so recovery preserves all unrelated Explorer changes.
    private const string Owner = "BingLan.TaskbarFullHide.PlainWindow.v1";

    internal static bool Owns(nint window) => GetPropW(window, Owner) == 1;

    internal static bool IsMasked(nint window) =>
        Owns(window) && (NativeMethods.GetExStyleOf(window) & Bits) == Bits
        && NativeMethods.GetLayeredWindowAttributes(window, out _, out var alpha, out var flags)
        && (flags & NativeMethods.LwaAlpha) != 0 && alpha == 0;

    internal static bool IsVisible(nint window) =>
        DockNativeMethods.IsWindowVisible(window) && !IsMasked(window);

    internal static bool Apply(nint window, uint pid)
    {
        if (!CanWrite(window, pid)) return false;
        var style = NativeMethods.GetExStyleOf(window);
        if (style == 0 || (!Owns(window) && ((style & Bits) != 0 || !SetPropW(window, Owner, 1))))
            return false;
        if ((style & Bits) != Bits)
            NativeMethods.SetWindowLongPtr(window, NativeMethods.GwlExStyle, (nint)(style | Bits));
        return TaskbarFullHideWindows.IsSameBar(window, pid) && Owns(window)
            && (NativeMethods.GetExStyleOf(window) & Bits) == Bits
            && SetLayeredWindowAttributes(window, 0, 0, NativeMethods.LwaAlpha) && IsMasked(window);
    }

    internal static bool Restore(nint window, uint pid)
    {
        if (!Owns(window)) return true;
        if (!CanWrite(window, pid) || !Owns(window)) return false;
        var style = NativeMethods.GetExStyleOf(window);
        if (style == 0) return false;
        if ((style & Bits) != 0)
        {
            NativeMethods.SetWindowLongPtr(window, NativeMethods.GwlExStyle, (nint)(style & ~Bits));
            var restored = NativeMethods.GetExStyleOf(window);
            if (restored == 0 || (restored & Bits) != 0) return false;
        }
        return RemovePropW(window, Owner) == 1;
    }

    private static bool CanWrite(nint window, uint pid) =>
        TaskbarFullHideWindows.IsSameBar(window, pid) && TaskbarFullHideWindows.Responsive(window)
        && TaskbarFullHideWindows.IsSameBar(window, pid);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetPropW(nint window, string name);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPropW(nint window, string name, nint data);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint RemovePropW(nint window, string name);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);
}

using System.Runtime.InteropServices;

namespace BingLan.App.Services;

/// <summary>
/// Win+V takeover: a low-level keyboard hook that exists only while the
/// owner has the takeover switch on. It watches for one chord — a Win
/// key held while V goes down — swallows that V (and the matching Win
/// release, so the Start menu does not mistake it for a lone Win tap)
/// and raises <see cref="WinVPressed"/>; every other key passes through
/// untouched and the callback does no work beyond the chord check, so
/// typing is never affected. The hook is installed and removed with the
/// switch, and disposed with the coordinator.
///
/// Coexistence: Windows' own clipboard panel never sees the swallowed
/// chord. Another tool running the same trick (EcoPaste offers the
/// same takeover) chains its hook next to this one — whichever hook
/// sits first in the chain and swallows wins the chord, so turning the
/// takeover on in two tools at once makes the winner depend on hook
/// order; the settings text does not promise otherwise.
/// </summary>
internal sealed class WinVInterceptService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint VkV = 0x56;
    private const uint VkLWin = 0x5B;
    private const uint VkRWin = 0x5C;

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int idHook,
        LowLevelKeyboardProc lpfn,
        nint hMod,
        uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    // The delegate is kept in a field for the hook's whole lifetime: an
    // unreferenced callback can be collected while Windows still calls it.
    private LowLevelKeyboardProc? _callback;
    private nint _hook;
    private bool _winKeyDown;
    private bool _winVHandled;
    private bool _disposed;

    /// <summary>
    /// Raised on the hook thread when Win+V is pressed. Subscribers
    /// must marshal to the UI thread before touching any window.
    /// </summary>
    internal event Action? WinVPressed;

    internal bool IsInstalled => _hook != 0;

    /// <summary>Installs or removes the hook to match the takeover switch.</summary>
    internal void Sync(bool takeOver)
    {
        if (_disposed)
        {
            return;
        }
        if (takeOver)
        {
            Install();
        }
        else
        {
            Uninstall();
        }
    }

    private void Install()
    {
        if (_hook != 0)
        {
            return;
        }
        _callback = HookCallback;
        _hook = SetWindowsHookEx(WhKeyboardLl, _callback, GetModuleHandle(null), 0);
        if (_hook == 0)
        {
            // Hook refused (policy, another security product): the
            // switch simply has no effect, typing is untouched either way.
            _callback = null;
        }
    }

    private void Uninstall()
    {
        if (_hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }
        _callback = null;
        _winKeyDown = false;
        _winVHandled = false;
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            var message = (int)wParam;
            var isDown = message is WmKeyDown or WmSysKeyDown;
            var isUp = message is WmKeyUp or WmSysKeyUp;
            if (data.VkCode is VkLWin or VkRWin)
            {
                if (isDown)
                {
                    _winKeyDown = true;
                }
                else if (isUp)
                {
                    _winKeyDown = false;
                    if (_winVHandled)
                    {
                        // The Win release that ends a handled Win+V:
                        // swallow it too, or the shell reads a lone Win
                        // tap and opens the Start menu.
                        _winVHandled = false;
                        return 1;
                    }
                }
            }
            else if (data.VkCode == VkV && isDown && _winKeyDown)
            {
                _winVHandled = true;
                WinVPressed?.Invoke();
                return 1;
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Uninstall();
    }
}

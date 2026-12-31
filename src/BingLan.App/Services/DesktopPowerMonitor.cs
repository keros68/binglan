using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace BingLan.App.Services;

/// <summary>Receives session display and battery-saver events on the existing hotkey HWND.</summary>
internal sealed class DesktopPowerMonitor : IDisposable
{
    // Interactive applications use SESSION_DISPLAY_STATUS, which includes remote sessions.
    // https://learn.microsoft.com/windows/win32/power/power-setting-guids
    private static readonly Guid SessionDisplay = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    private static readonly Guid PowerSaving = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
    private const int WmPowerBroadcast = 0x0218;
    private const int PowerSettingChange = 0x8013;
    private readonly HwndSource _source;
    private readonly nint _displayRegistration;
    private readonly nint _savingRegistration;
    private bool _disposed;

    internal DesktopPowerMonitor(nint window)
    {
        _source = HwndSource.FromHwnd(window) ?? throw new ArgumentException("Missing hotkey HWND.", nameof(window));
        _source.AddHook(OnMessage);
        var display = SessionDisplay;
        var saving = PowerSaving;
        _displayRegistration = RegisterPowerSettingNotification(window, ref display, 0);
        _savingRegistration = RegisterPowerSettingNotification(window, ref saving, 0);
    }

    internal event Action? Changed;
    internal bool DisplayOff { get; private set; }
    internal bool EnergySaving { get; private set; }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed || message != WmPowerBroadcast) return 0;
        // Automatic resume also covers unattended wakes. Only the session display message
        // establishes whether any of our surfaces can actually be seen.
        if (wParam != PowerSettingChange || lParam == 0) return 0;
        // POWERBROADCAST_SETTING has a GUID, a DWORD length, then the DWORD payload.
        if (Marshal.ReadInt32(lParam, 16) != sizeof(uint)) return 0;
        var id = Marshal.PtrToStructure<Guid>(lParam);
        var value = Marshal.ReadInt32(lParam, 20);
        var changed = false;
        if (id == SessionDisplay && value is >= 0 and <= 2)
        {
            changed = DisplayOff != (value == 0);
            DisplayOff = value == 0;
        }
        else if (id == PowerSaving && value is 0 or 1)
        {
            changed = EnergySaving != (value != 0);
            EnergySaving = value != 0;
        }
        if (changed) Changed?.Invoke();
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_displayRegistration != 0) UnregisterPowerSettingNotification(_displayRegistration);
        if (_savingRegistration != 0) UnregisterPowerSettingNotification(_savingRegistration);
        _source.RemoveHook(OnMessage);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint RegisterPowerSettingNotification(nint recipient, ref Guid setting, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(nint registration);
}

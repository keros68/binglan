using System.Runtime.InteropServices;
using BingLan.Core.Dock;

namespace BingLan.App.Interop;

/// <summary>Result of switching a radio or the hotspot; values match RadioBridge.cpp.</summary>
internal enum RadioSwitchResult
{
    Done = 0,
    Denied = 1,
    Unavailable = 2,
    Failed = 3
}

/// <summary>
/// The WLAN and Bluetooth radios and the mobile hotspot, through the native bridge in
/// BingLan.Composition. Calls block for up to a few seconds: run them off the UI thread.
/// </summary>
internal static class RadioNativeInterop
{
    internal const int WifiKind = 0;
    internal const int BluetoothKind = 1;

    internal static DockRadioState ReadRadio(int kind)
    {
        try
        {
            return BingLanRadio_GetState(kind, out var state) >= 0 ? ToState(state) : DockRadioState.None;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return DockRadioState.None;
        }
    }

    internal static RadioSwitchResult SetRadio(int kind, bool on)
    {
        try
        {
            return BingLanRadio_SetState(kind, on ? 1 : 0, out var result) >= 0
                ? (RadioSwitchResult)result
                : RadioSwitchResult.Failed;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return RadioSwitchResult.Unavailable;
        }
    }

    internal static (DockRadioState State, int Clients) ReadHotspot()
    {
        try
        {
            return BingLanHotspot_GetState(out var state, out var clients) >= 0
                ? (ToState(state), clients)
                : (DockRadioState.None, 0);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return (DockRadioState.None, 0);
        }
    }

    internal static RadioSwitchResult SetHotspot(bool on)
    {
        try
        {
            return BingLanHotspot_SetState(on ? 1 : 0, out var result) >= 0
                ? (RadioSwitchResult)result
                : RadioSwitchResult.Failed;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return RadioSwitchResult.Unavailable;
        }
    }

    private static DockRadioState ToState(int value) =>
        Enum.IsDefined(typeof(DockRadioState), value) ? (DockRadioState)value : DockRadioState.None;

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanRadio_GetState(int kind, out int state);

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanRadio_SetState(int kind, int on, out int result);

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanHotspot_GetState(out int state, out int clients);

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanHotspot_SetState(int on, out int result);
}

using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    /// <summary>
    /// Backs the Dock control center with the top bar's environment, so both read and change
    /// the system through the same serialized services.
    /// </summary>
    private sealed class DockControlCenterServices(WidgetCoordinator owner) : IDockControlCenterServices
    {
        public ITopBarEnvironment Environment => owner._topBarEnvironment;

        public bool AlertsMuted => owner._alertsMuted;

        public void SetAlertsMuted(bool muted) => owner.SetAlertsMuted(muted);

        public Task<(DockRadioState Wifi, DockRadioState Bluetooth, DockRadioState Hotspot, int HotspotClients)> ReadRadiosAsync() =>
            Task.Run(() =>
            {
                var (hotspot, clients) = RadioNativeInterop.ReadHotspot();
                return (RadioNativeInterop.ReadRadio(RadioNativeInterop.WifiKind),
                    RadioNativeInterop.ReadRadio(RadioNativeInterop.BluetoothKind), hotspot, clients);
            });

        public Task<RadioSwitchResult> SetRadioAsync(int kind, bool on) =>
            Task.Run(() => RadioNativeInterop.SetRadio(kind, on));

        public Task<RadioSwitchResult> SetHotspotAsync(bool on) =>
            Task.Run(() => RadioNativeInterop.SetHotspot(on));
    }
}

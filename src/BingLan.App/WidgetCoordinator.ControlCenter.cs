using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;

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

        public IDisposable? SubscribeAudioChanges(Action changed) => AudioEndpointVolumeInterop.SubscribeChanges(changed);

        public void ReportActivity(nint monitor, TopBarActivity activity) =>
            owner._topBar.ShowActivityFeedback(monitor, activity);

        public bool AlertsMuted => owner._alertsMuted;

        public void SetAlertsMuted(bool muted) => owner.SetAlertsMuted(muted);

        public Task<(DockRadioState Wifi, DockRadioState Bluetooth)> ReadRadiosAsync() =>
            Task.Run(() => (RadioNativeInterop.ReadRadio(RadioNativeInterop.WifiKind),
                RadioNativeInterop.ReadRadio(RadioNativeInterop.BluetoothKind)));

        public Task<RadioSwitchResult> SetRadioAsync(int kind, bool on) =>
            Task.Run(() => RadioNativeInterop.SetRadio(kind, on));

        public int? LastExternalBrightnessCount { get; private set; }

        public async Task<IReadOnlyList<ExternalMonitorBrightness>> ReadExternalMonitorsAsync()
        {
            var monitors = await Task.Run(MonitorBrightnessInterop.ReadExternalMonitors);
            LastExternalBrightnessCount = monitors.Count;
            return monitors;
        }

        private readonly SemaphoreSlim _brightnessGate = new(1, 1);
        private long _brightnessTicket;

        public async Task<bool> SetExternalBrightnessAsync(string deviceName, int percent)
        {
            // DDC/CI writes are slow; a drag queues many, and only the newest is sent.
            var ticket = Interlocked.Increment(ref _brightnessTicket);
            await _brightnessGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return ticket == Interlocked.Read(ref _brightnessTicket)
                    && await Task.Run(() => MonitorBrightnessInterop.SetExternalBrightness(deviceName, percent)).ConfigureAwait(false);
            }
            finally
            {
                _brightnessGate.Release();
            }
        }
    }
}

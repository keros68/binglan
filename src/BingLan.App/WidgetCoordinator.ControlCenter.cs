using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Dock;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    /// <summary>
    /// Backs the Dock control center with the services the top bar already uses; every read
    /// happens when the panel opens, with no polling of its own.
    /// </summary>
    private sealed class DockControlCenterServices(WidgetCoordinator owner) : IDockControlCenterServices
    {
        public async Task<DockControlCenterSnapshot> ReadSnapshotAsync()
        {
            var (network, microphoneMuted) = await Task.Run(() =>
                (TopBarWifiInterop.ReadNetworkSnapshot(), AudioEndpointVolumeInterop.ReadMicrophoneMuted()));
            var wifiConnected = network.IsConnected && network.IsWireless;
            return new DockControlCenterSnapshot(
                wifiConnected,
                wifiConnected ? network.CurrentSsid : null,
                owner._alertsMuted,
                microphoneMuted,
                owner._scheduledShutdown.GetTargetUtc());
        }

        public void SetAlertsMuted(bool muted) => owner.SetAlertsMuted(muted);

        public Task<ScheduledShutdownResult> ScheduleShutdownAsync(int minutes) =>
            owner._scheduledShutdown.ScheduleAsync(minutes);

        public Task<ScheduledShutdownResult> CancelScheduledShutdownAsync() =>
            owner._scheduledShutdown.CancelAsync();

        public Task<bool> SetMicrophoneMutedAsync(bool muted) =>
            Task.Run(() => AudioEndpointVolumeInterop.SetMicrophoneMuted(muted));
    }
}

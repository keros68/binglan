using BingLan.App.Windows;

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
    }
}

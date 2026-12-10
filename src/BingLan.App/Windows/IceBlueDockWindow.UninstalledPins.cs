using System.IO;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// Removes pins of uninstalled apps. The Dock's own refresh starts a check at most once per
/// <see cref="DockUninstalledPinRules.CheckInterval"/>; a pin found missing is checked again
/// after <see cref="DockUninstalledPinRules.ConfirmDelay"/> and removed when still missing.
/// A failed launch from the Dock checks at once and removes what is missing right away.
/// Disk and shell probes run off the UI thread (<see cref="DockUninstalledPinRules"/>).
/// </summary>
public partial class IceBlueDockWindow
{
    private DateTime _lastUninstalledPinCheckUtc = DateTime.MinValue;
    private HashSet<string> _uninstalledPinSuspects = new(StringComparer.Ordinal);
    private HashSet<string> _runningPinKeys = new(StringComparer.Ordinal);
    private DispatcherTimer? _uninstalledPinConfirmTimer;
    private bool _uninstalledPinCheckRunning;

    private void ScheduleUninstalledPinCheck(IReadOnlyList<DockItem> items)
    {
        // A pinned app that is running is installed, even if its exe is being replaced.
        _runningPinKeys = items
            .Where(item => item.Pinned is not null && (item.Group is not null || item.IsRunningInBackground))
            .Select(item => DockPinRules.IdentityKey(item.Pinned!))
            .ToHashSet(StringComparer.Ordinal);
        if (DockUninstalledPinRules.IsCheckDue(_lastUninstalledPinCheckUtc, DateTime.UtcNow))
        {
            StartUninstalledPinCheck(confirmAtOnce: false);
        }
    }

    /// <summary>Checks right after a launch from the Dock failed; missing pins go at once.</summary>
    private void CheckUninstalledPinsAfterFailedLaunch() => StartUninstalledPinCheck(confirmAtOnce: true);

    private void StartUninstalledPinCheck(bool confirmAtOnce)
    {
        if (_uninstalledPinCheckRunning || _closing)
        {
            return;
        }

        _lastUninstalledPinCheckUtc = DateTime.UtcNow;
        var pins = _state.PinnedApps
            .Where(pin => !DockPinRules.IsPathPin(pin) && !_runningPinKeys.Contains(DockPinRules.IdentityKey(pin)))
            .ToArray();
        _ = CheckUninstalledPinsAsync(pins, confirmAtOnce);
    }

    private async Task CheckUninstalledPinsAsync(DockPinnedApp[] pins, bool confirmAtOnce)
    {
        _uninstalledPinCheckRunning = true;
        try
        {
            var missing = await Task.Run(() => pins
                .Where(pin => DockUninstalledPinRules.LooksUninstalled(
                    pin, File.Exists, IsOnReadyFixedDrive, DockAppResolver.AppsFolderItemExists))
                .Select(DockPinRules.IdentityKey)
                .ToArray());
            if (_closing)
            {
                return;
            }

            var previous = confirmAtOnce
                ? missing.ToHashSet(StringComparer.Ordinal)
                : _uninstalledPinSuspects;
            var (remove, suspects) = DockUninstalledPinRules.Confirm(previous, missing);
            _uninstalledPinSuspects = suspects;
            var removed = false;
            foreach (var key in remove)
            {
                var pin = _state.PinnedApps.FirstOrDefault(candidate => DockPinRules.IdentityKey(candidate) == key);
                if (pin is not null && DockPinRules.Unpin(_state, key))
                {
                    DockAppResolver.IconStore?.Delete(pin.IconFile);
                    removed = true;
                }
            }
            if (removed)
            {
                PinsChanged();
            }
            if (suspects.Count > 0)
            {
                ArmUninstalledPinConfirm();
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Dock 已卸载应用检查失败：{exception}");
        }
        finally
        {
            _uninstalledPinCheckRunning = false;
        }
    }

    private void ArmUninstalledPinConfirm()
    {
        if (_uninstalledPinConfirmTimer is null)
        {
            _uninstalledPinConfirmTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = DockUninstalledPinRules.ConfirmDelay
            };
            _uninstalledPinConfirmTimer.Tick += (_, _) =>
            {
                _uninstalledPinConfirmTimer.Stop();
                StartUninstalledPinCheck(confirmAtOnce: false);
            };
        }
        _uninstalledPinConfirmTimer.Stop();
        _uninstalledPinConfirmTimer.Start();
    }

    private static bool IsOnReadyFixedDrive(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed && drive.IsReady;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}

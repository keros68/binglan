using System.IO;
using BingLan.App.Dock;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// Removes pins of uninstalled apps. Runs from the Dock's own refresh at most once per
/// <see cref="DockUninstalledPinRules.CheckInterval"/>, probes the disk and shell off the UI
/// thread, and removes a pin only when two checks in a row find it gone
/// (<see cref="DockUninstalledPinRules"/>).
/// </summary>
public partial class IceBlueDockWindow
{
    private DateTime _lastUninstalledPinCheckUtc = DateTime.MinValue;
    private HashSet<string> _uninstalledPinSuspects = new(StringComparer.Ordinal);
    private bool _uninstalledPinCheckRunning;

    private void ScheduleUninstalledPinCheck(IReadOnlyList<DockItem> items)
    {
        var now = DateTime.UtcNow;
        if (_uninstalledPinCheckRunning || !DockUninstalledPinRules.IsCheckDue(_lastUninstalledPinCheckUtc, now))
        {
            return;
        }

        _lastUninstalledPinCheckUtc = now;
        // A pinned app that is running is installed, even if its exe is being replaced.
        var running = items
            .Where(item => item.Pinned is not null && (item.Group is not null || item.IsRunningInBackground))
            .Select(item => DockPinRules.IdentityKey(item.Pinned!))
            .ToHashSet(StringComparer.Ordinal);
        var pins = _state.PinnedApps
            .Where(pin => !DockPinRules.IsPathPin(pin) && !running.Contains(DockPinRules.IdentityKey(pin)))
            .ToArray();
        _ = CheckUninstalledPinsAsync(pins);
    }

    private async Task CheckUninstalledPinsAsync(DockPinnedApp[] pins)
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

            var (remove, suspects) = DockUninstalledPinRules.Confirm(_uninstalledPinSuspects, missing);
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

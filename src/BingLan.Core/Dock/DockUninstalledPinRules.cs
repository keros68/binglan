using BingLan.Core.Models;

namespace BingLan.Core.Dock;

/// <summary>
/// Decides when an app pinned to the Dock has been uninstalled and its pin can be removed.
/// Checks run at most once per <see cref="CheckInterval"/>; a pin found gone is checked again
/// after <see cref="ConfirmDelay"/> and removed only if it is still gone, so an app whose exe
/// is being replaced by an update is not mistaken for an uninstall. Folder and file pins are
/// never removed here.
/// </summary>
public static class DockUninstalledPinRules
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan ConfirmDelay = TimeSpan.FromSeconds(30);

    public static bool IsCheckDue(DateTime lastCheckUtc, DateTime nowUtc) =>
        nowUtc - lastCheckUtc >= CheckInterval;

    /// <summary>
    /// True when nothing the pin can start from is left. An executable on a drive that is not
    /// a ready local fixed drive (network share, removable or locked drive) counts as present,
    /// because it may only be offline.
    /// </summary>
    public static bool LooksUninstalled(
        DockPinnedApp pin,
        Func<string, bool> fileExists,
        Func<string, bool> isOnReadyFixedDrive,
        Func<string, bool> appModelExists)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (DockPinRules.IsPathPin(pin))
        {
            return false;
        }

        var appModelId = pin.AppUserModelId?.Trim();
        var executable = pin.ExecutablePath?.Trim();
        if (string.IsNullOrEmpty(appModelId) && string.IsNullOrEmpty(executable))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(appModelId) && appModelExists(appModelId))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(executable)
            && (!isOnReadyFixedDrive(executable) || fileExists(executable)))
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Compares this check with the previous one: pins missing both times are returned for
    /// removal, pins missing for the first time become the suspects for the next check.
    /// </summary>
    public static (IReadOnlyList<string> Remove, HashSet<string> Suspects) Confirm(
        IReadOnlySet<string> previousSuspects,
        IEnumerable<string> missingNow)
    {
        ArgumentNullException.ThrowIfNull(previousSuspects);
        ArgumentNullException.ThrowIfNull(missingNow);
        var remove = new List<string>();
        var suspects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in missingNow)
        {
            if (previousSuspects.Contains(key))
            {
                remove.Add(key);
            }
            else
            {
                suspects.Add(key);
            }
        }
        return (remove, suspects);
    }
}

namespace BingLan.Core.Taskbar;

/// <summary>The Windows calls a pending auto-hide cleanup needs, passed in so the rule can be tested.</summary>
public sealed record StoredAutoHideProbe(
    Func<bool> HasTaskbarWindow,
    Func<bool> IsAutoHideOnNow,
    Func<bool> IsAutoHideStored,
    Func<bool> TryClearStoredAutoHide);

/// <summary>
/// Windows 11 can keep the auto-hide flag in <c>StuckRects3</c> after the taskbar was put back
/// to "always show", and then hides the taskbar again at the next sign-in. When a restore
/// cannot clear that stored flag, it leaves a small marker instead of failing: the taskbar
/// itself is already back, every mode stays available, and a later start or mode change
/// clears the flag. The marker is per user, like the flag, and holds no content.
/// </summary>
public static class TaskbarStoredAutoHideCleanup
{
    public const string MarkerFileName = "taskbar-autohide-cleanup.flag";

    /// <summary>Records that the stored flag still needs clearing.</summary>
    public static void MarkPending(string markerPath)
    {
        try
        {
            if (Path.GetDirectoryName(markerPath) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(markerPath, string.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without the marker the flag is simply not retried; nothing else depends on it.
        }
    }

    /// <summary>
    /// Clears the stored flag when a marker asks for it. With no taskbar window Windows
    /// reports "not hidden", which says nothing, so the marker waits. When auto-hide is on
    /// right now the user chose it again, and the marker is dropped without touching the
    /// flag. Returns true when no cleanup is pending afterwards.
    /// </summary>
    public static bool TryRunPending(string markerPath, StoredAutoHideProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (!File.Exists(markerPath))
        {
            return true;
        }
        if (!probe.HasTaskbarWindow())
        {
            return false;
        }
        if (!probe.IsAutoHideOnNow()
            && probe.IsAutoHideStored()
            && (!probe.TryClearStoredAutoHide() || probe.IsAutoHideStored()))
        {
            return false;
        }

        try
        {
            File.Delete(markerPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return true;
    }
}

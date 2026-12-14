namespace BingLan.Core.Dock;

public enum AppBarMessage
{
    Register,
    Unregister
}

public sealed class AppBarReservationState
{
    public bool IsRegistered { get; private set; }

    public IReadOnlyList<AppBarMessage> Apply(bool reserveWorkArea, bool targetChanged = false)
    {
        if (reserveWorkArea && !IsRegistered)
        {
            IsRegistered = true;
            return [AppBarMessage.Register];
        }

        if (reserveWorkArea && IsRegistered && targetChanged)
        {
            return [AppBarMessage.Unregister, AppBarMessage.Register];
        }

        if (!reserveWorkArea && IsRegistered)
        {
            IsRegistered = false;
            return [AppBarMessage.Unregister];
        }

        return [];
    }

    /// <summary>
    /// Verifies that the strip Explorer returned actually sits inside the target monitor
    /// with at least the requested thickness (for instance, a shared interior edge in a
    /// vertically stacked dual-monitor layout can collapse the strip to zero height).
    /// </summary>
    public static bool IsValidStrip(PixelRect strip, PixelRect monitorBounds, int minimumThickness) =>
        IsValidStrip(strip, monitorBounds, minimumThickness, DockEdge.Bottom);

    public static bool IsValidStrip(PixelRect strip, PixelRect monitorBounds, int minimumThickness, DockEdge edge)
    {
        if (!monitorBounds.HasArea || !strip.HasArea)
        {
            return false;
        }

        var vertical = edge is DockEdge.Left or DockEdge.Right;
        var actualThickness = vertical ? strip.Width : strip.Height;
        var monitorSpan = vertical ? monitorBounds.Width : monitorBounds.Height;
        return actualThickness >= Math.Min(Math.Max(1, minimumThickness), monitorSpan)
            && strip.Left >= monitorBounds.Left
            && strip.Right <= monitorBounds.Right
            && strip.Top >= monitorBounds.Top
            && strip.Bottom <= monitorBounds.Bottom;
    }

    /// <summary>
    /// Whether the monitor a bar was placed on no longer matches what Windows reports now:
    /// the device is gone, or it reports other bounds or another DPI. After switching from a
    /// laptop screen to an external one, the work-area notice can arrive after the bar was
    /// placed with the in-between monitor state; placing it again from that snapshot would
    /// leave it at the old screen's height.
    /// </summary>
    public static bool IsSnapshotStale(
        string deviceName,
        PixelRect bounds,
        uint dpi,
        IEnumerable<(string DeviceName, PixelRect Bounds, uint Dpi)> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        foreach (var candidate in current)
        {
            if (string.Equals(candidate.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return candidate.Bounds != bounds || candidate.Dpi != dpi;
            }
        }

        return true;
    }

    public static bool HasMonitorTargetChanged(
        string? previousDeviceName,
        PixelRect previousBounds,
        uint previousDpi,
        string currentDeviceName,
        PixelRect currentBounds,
        uint currentDpi) =>
        previousDeviceName is not null
        && (!string.Equals(previousDeviceName, currentDeviceName, StringComparison.OrdinalIgnoreCase)
            || previousBounds != currentBounds
            || previousDpi != currentDpi);

    /// <summary>
    /// The failure count after one more failed reservation, or null once the retries are used
    /// up. Explorer updates the work area some time after a scale change and sends a burst of
    /// notices meanwhile, each of which places the bar again. Failures while a retry is already
    /// pending therefore count once, so the retries span their full waiting time.
    /// </summary>
    public static int? CountReserveFailure(int failures, bool retryPending, int limit) =>
        retryPending ? failures
        : failures < limit ? failures + 1
        : null;

    public IReadOnlyList<AppBarMessage> Release()
    {
        if (!IsRegistered)
        {
            return [];
        }

        IsRegistered = false;
        return [AppBarMessage.Unregister];
    }

    public void ResetRegistration() => IsRegistered = false;

    public void MarkRegisterFailed() => IsRegistered = false;
}

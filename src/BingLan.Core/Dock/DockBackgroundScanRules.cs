namespace BingLan.Core.Dock;

/// <summary>
/// Pure backoff rules for the dock's background-process scan used to keep tray-resident
/// pinned apps (e.g. WeChat, QQ) lit while avoiding continuous full-process polling at idle.
/// </summary>
public static class DockBackgroundScanRules
{
    public const int ActiveIntervalMs = 2_000;

    public static int ResolveIntervalMs(int unchangedScans) =>
        unchangedScans switch
        {
            <= 0 => ActiveIntervalMs,
            1 => 4_000,
            2 => 6_000,
            _ => 10_000
        };
}

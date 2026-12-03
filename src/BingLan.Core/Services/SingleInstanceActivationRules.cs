using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Pure rules deciding when a second BingLan launch or a self-targeted Dock pin should
/// surface the running instance's settings window instead of silently exiting or spawning
/// a duplicate process.
/// </summary>
public static class SingleInstanceActivationRules
{
    public const string StartupSwitch = "--startup";

    private const string ReplaceSwitch = "--replace";
    private const string WaitForPreviousSwitch = "--wait-for-previous";
    private const string WaitPidSwitchPrefix = "--wait-pid=";
    private const string UnelevatedHandoffSwitchPrefix = "--unelevated-handoff=";
    private const string RestoreTaskbarSwitch = "--restore-taskbar";

    public static string ActivateSignalName(string instanceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        return instanceName + ".Activate";
    }

    public static string OwnerPidMapName(string instanceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        return instanceName + ".Pid";
    }

    public static string BuildStartupCommand(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath.Trim().Trim('"')}\" {StartupSwitch}";
    }

    public static string BuildLegacyStartupCommand(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath.Trim().Trim('"')}\"";
    }

    public static bool MatchesStartupCommand(string? registeredValue, string executablePath)
    {
        if (string.IsNullOrWhiteSpace(registeredValue) || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        var trimmed = registeredValue.Trim();
        return string.Equals(trimmed, BuildStartupCommand(executablePath), StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, BuildLegacyStartupCommand(executablePath), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLegacyStartupCommand(string? registeredValue, string executablePath) =>
        !string.IsNullOrWhiteSpace(registeredValue)
        && !string.IsNullOrWhiteSpace(executablePath)
        && string.Equals(registeredValue.Trim(), BuildLegacyStartupCommand(executablePath), StringComparison.OrdinalIgnoreCase);

    public static bool ShouldSignalRunningInstance(IReadOnlyList<string>? arguments)
    {
        if (arguments is null)
        {
            return true;
        }

        foreach (var raw in arguments)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var argument = raw.Trim();
            if (string.Equals(argument, StartupSwitch, StringComparison.OrdinalIgnoreCase)
                || string.Equals(argument, ReplaceSwitch, StringComparison.OrdinalIgnoreCase)
                || string.Equals(argument, WaitForPreviousSwitch, StringComparison.OrdinalIgnoreCase)
                || string.Equals(argument, RestoreTaskbarSwitch, StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith(WaitPidSwitchPrefix, StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith(UnelevatedHandoffSwitchPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsCurrentExecutableLaunchTarget(
        DockPinnedApp? target,
        string? currentExecutablePath,
        bool currentIsInteractiveQa,
        bool executableHasPreviewMarker)
    {
        if (target is null
            || DockPinRules.IsPathPin(target)
            || !string.IsNullOrWhiteSpace(target.TargetPath)
            || !string.IsNullOrWhiteSpace(target.Arguments)
            || string.IsNullOrWhiteSpace(target.ExecutablePath)
            || string.IsNullOrWhiteSpace(currentExecutablePath))
        {
            return false;
        }

        // An argument-free launch selects InteractiveQa only when the preview marker exists
        // next to the executable; never route a production pin to a "--interactive-qa" instance.
        if (executableHasPreviewMarker != currentIsInteractiveQa)
        {
            return false;
        }

        var normalizedTarget = WindowGrouping.NormalizeExecutablePath(target.ExecutablePath.Trim().Trim('"'));
        var normalizedCurrent = WindowGrouping.NormalizeExecutablePath(currentExecutablePath.Trim().Trim('"'));
        return normalizedTarget.Length > 0
            && string.Equals(normalizedTarget, normalizedCurrent, StringComparison.OrdinalIgnoreCase);
    }
}

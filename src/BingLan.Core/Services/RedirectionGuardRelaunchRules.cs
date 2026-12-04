using System.Text;
using BingLan.Core.Dock;

namespace BingLan.Core.Services;

/// <summary>
/// Decides when BingLan should relaunch itself with the desktop shell as its parent process
/// so child processes launched by BingLan do not inherit RedirectionGuard, and builds the
/// quoted command line for that relaunch.
/// </summary>
public static class RedirectionGuardRelaunchRules
{
    public const string RelaunchedSwitch = "--redirection-guard-relaunched";
    public const string RestoreTaskbarGuardSwitch = "--restore-taskbar-guard";
    private const string RestoreTaskbarSwitch = "--restore-taskbar";

    public static bool ShouldRelaunch(
        bool redirectionTrustEnforced,
        bool isElevated,
        bool isGuardImage,
        IReadOnlyList<string>? arguments)
    {
        if (!redirectionTrustEnforced || isElevated || isGuardImage)
        {
            return false;
        }

        if (arguments is not null)
        {
            foreach (var argument in arguments)
            {
                if (string.Equals(argument, RelaunchedSwitch, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(argument, RestoreTaskbarSwitch, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(argument, RestoreTaskbarGuardSwitch, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static string BuildCommandLine(string executablePath, IReadOnlyList<string>? arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        var builder = new StringBuilder();
        builder.Append(DockFileDropRules.QuoteArgument(executablePath));

        var hasRelaunchedSwitch = false;
        if (arguments is not null)
        {
            foreach (var argument in arguments)
            {
                var value = argument ?? string.Empty;
                if (string.Equals(value, RelaunchedSwitch, StringComparison.OrdinalIgnoreCase))
                {
                    hasRelaunchedSwitch = true;
                }

                builder.Append(' ');
                builder.Append(DockFileDropRules.QuoteArgument(value));
            }
        }

        if (!hasRelaunchedSwitch)
        {
            builder.Append(' ');
            builder.Append(DockFileDropRules.QuoteArgument(RelaunchedSwitch));
        }

        return builder.ToString();
    }
}

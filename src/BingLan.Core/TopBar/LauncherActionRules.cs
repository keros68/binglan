using System.Globalization;
using BingLan.Core.Models;

namespace BingLan.Core.TopBar;

public enum LauncherActionKind { Settings, Countdown }

public sealed record LauncherQuickAction(LauncherActionKind Kind, string Query, int Seconds = 0);

/// <summary>Explicit local commands. Parsing never changes configuration or starts work.</summary>
public static class LauncherActionRules
{
    private static readonly string[] SettingsPrefixes = ["冰蓝设置", "/设置", "/settings"];

    public static LauncherQuickAction? Parse(string text)
    {
        var query = text.Trim();
        foreach (var prefix in SettingsPrefixes)
        {
            if (query.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (query.Length == prefix.Length || char.IsWhiteSpace(query[prefix.Length])))
                return new(LauncherActionKind.Settings, query[prefix.Length..].Trim());
        }
        if (query.StartsWith("设置 ", StringComparison.Ordinal))
            return new(LauncherActionKind.Settings, query[3..].Trim());
        string? length = null;
        if (query.StartsWith("timer ", StringComparison.OrdinalIgnoreCase)) length = query[6..];
        else if (query.StartsWith("计时 ", StringComparison.Ordinal)) length = query[3..];
        else if (query.StartsWith("倒计时 ", StringComparison.Ordinal)) length = query[4..];
        if (length is null) return null;
        length = length.Trim();
        if (length.EndsWith("分钟", StringComparison.Ordinal)) length = length[..^2].TrimEnd();
        return int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && minutes is >= 1 and <= 1440
            ? new(LauncherActionKind.Countdown, string.Empty, minutes * 60) : null;
    }

    public static bool TryStartCountdown(FocusAssistantState state, int seconds, DateTimeOffset now)
    {
        if (seconds is < 60 or > 86400 || seconds % 60 != 0 || !CanStartCountdown(state)) return false;
        state.Mode = FocusCardMode.Countdown;
        state.CountdownSeconds = state.CountdownRemainingSeconds = seconds;
        FocusAssistantRules.StartCountdown(state, now);
        return true;
    }

    public static bool CanStartCountdown(FocusAssistantState state) =>
        !state.CountdownRunning && !state.PhaseRunning && !state.CountdownLoop
        && string.IsNullOrWhiteSpace(state.CountdownTaskName)
        && (state.PhaseRemainingSeconds <= 0 || state.PhaseRemainingSeconds == FocusAssistantRules.PhaseSeconds(state, state.Phase))
        && (state.CountdownRemainingSeconds <= 0 || state.CountdownRemainingSeconds == state.CountdownSeconds);
}

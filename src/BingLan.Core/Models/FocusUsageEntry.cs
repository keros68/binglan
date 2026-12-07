using System.Globalization;
using System.Text;

namespace BingLan.Core.Models;

/// <summary>Which of the three timers produced a usage row; each is exported on its own.</summary>
public enum FocusUsageKind
{
    Countdown = 0,
    Pomodoro = 1,
    Reminder = 2
}

/// <summary>
/// One finished run of a timer. Kept as plain data so the card can log it from any code path and
/// the settings page can export it without knowing where it came from.
/// </summary>
public sealed class FocusUsageEntry
{
    public FocusUsageKind Kind { get; set; }

    /// <summary>Task name for a countdown or focus round, reminder name for a check-in.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What actually happened: 倒计时 / 专注 / 短休 / 长休 / 打卡.</summary>
    public string Phase { get; set; } = string.Empty;

    public double Minutes { get; set; }

    public DateTimeOffset At { get; set; }
}

/// <summary>Bounded append-only usage log behind the three "export record" buttons.</summary>
public static class FocusUsageRules
{
    /// <summary>Roughly a year of heavy use; old rows fall off the front so the state file stays small.</summary>
    public const int MaxEntries = 1200;

    public static void Log(
        FocusAssistantState state,
        FocusUsageKind kind,
        string? name,
        string phase,
        double minutes,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.Usage ??= [];
        state.Usage.Add(new FocusUsageEntry
        {
            Kind = kind,
            Name = (name ?? string.Empty).Trim(),
            Phase = phase ?? string.Empty,
            Minutes = double.IsFinite(minutes) ? Math.Round(Math.Max(0d, minutes), 1) : 0d,
            At = at
        });
        Trim(state);
    }

    public static void Trim(FocusAssistantState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Usage is not { } usage || usage.Count <= MaxEntries)
        {
            return;
        }
        usage.RemoveRange(0, usage.Count - MaxEntries);
    }

    public static int Count(FocusAssistantState state, FocusUsageKind kind)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Usage?.Count(entry => entry is not null && entry.Kind == kind) ?? 0;
    }

    public static string KindLabel(FocusUsageKind kind) => kind switch
    {
        FocusUsageKind.Pomodoro => "番茄",
        FocusUsageKind.Reminder => "循环提醒",
        _ => "倒计时"
    };

    /// <summary>
    /// CSV with a header, oldest first. Callers write it with a UTF-8 BOM so Excel reads the
    /// Chinese columns correctly.
    /// </summary>
    public static string ToCsv(FocusAssistantState state, FocusUsageKind kind)
    {
        ArgumentNullException.ThrowIfNull(state);
        var builder = new StringBuilder();
        builder.AppendLine("时间,类型,名称,内容,时长（分钟）");
        var rows = (state.Usage ?? [])
            .Where(entry => entry is not null && entry.Kind == kind)
            .OrderBy(entry => entry.At);
        foreach (var entry in rows)
        {
            builder.Append(entry.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                .Append(',')
                .Append(Quote(KindLabel(kind)))
                .Append(',')
                .Append(Quote(entry.Name))
                .Append(',')
                .Append(Quote(entry.Phase))
                .Append(',')
                .Append(entry.Minutes.ToString("0.#", CultureInfo.InvariantCulture))
                .AppendLine();
        }
        return builder.ToString();
    }

    private static string Quote(string? value)
    {
        var text = value ?? string.Empty;
        if (NeedsFormulaNeutralization(text))
        {
            text = "'" + text;
        }
        if (text.IndexOfAny([',', '"', '\n', '\r']) < 0)
        {
            return text;
        }
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static bool NeedsFormulaNeutralization(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }
        if (text[0] is '\t' or '\r')
        {
            return true;
        }
        var trimmed = text.AsSpan().TrimStart();
        return !trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@';
    }
}

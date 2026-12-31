using BingLan.Core.Models;

namespace BingLan.Core.TopBar;

public enum TopBarActivityKind { Date, Todos, Countdown, Phase, Volume, Muted, Brightness }

public readonly record struct TopBarActivity(TopBarActivityKind Kind, int Value = 0)
{
    public bool IsFeedback => Kind is TopBarActivityKind.Volume or TopBarActivityKind.Muted or TopBarActivityKind.Brightness;
    public bool NeedsSeconds => IsFeedback || Kind is TopBarActivityKind.Countdown or TopBarActivityKind.Phase;

    public static TopBarActivity Resolve(FocusAssistantState? focus, DateTimeOffset now, int todos,
        TopBarActivity feedback, long remainingMilliseconds, bool quiet)
    {
        if (quiet) return default;
        if (feedback.IsFeedback && remainingMilliseconds > 0) return feedback;
        if (focus is not null)
        {
            var countdown = focus.CountdownRunning ? FocusAssistantRules.CountdownRemaining(focus, now) : 0;
            var phase = focus.PhaseRunning ? FocusAssistantRules.PhaseRemaining(focus, now) : 0;
            if (countdown > 0 && (phase <= 0 || countdown <= phase))
                return new(TopBarActivityKind.Countdown, countdown);
            if (phase > 0) return new(TopBarActivityKind.Phase, phase);
        }
        return todos > 0 ? new(TopBarActivityKind.Todos, todos) : default;
    }
}

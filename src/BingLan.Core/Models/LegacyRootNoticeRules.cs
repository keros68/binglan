namespace BingLan.Core.Models;

public sealed record RootBindingCandidate(
    string MonitorKey,
    bool IsPrimary,
    bool IsPersistentIdentity,
    string? DisplayLabel = null,
    int DisplayIndex = 0);

public readonly record struct LegacyRootNoticeEvaluation(
    bool ShouldNotify,
    bool TrayVisible,
    bool CloseWindow,
    bool AutoShowWindow,
    bool NextAutoShown,
    RootBindingCandidate? Candidate,
    string? CandidateDescription);

public static class LegacyRootNoticeRules
{
    private static readonly DesktopComponentKind[] InformationComponentKinds =
    [
        DesktopComponentKind.TimeDate,
        DesktopComponentKind.Greeting,
        DesktopComponentKind.Weather,
        DesktopComponentKind.Performance,
        DesktopComponentKind.AudioVisualizer
    ];

    public static bool ShouldNotify(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return ScreenProfileAccessor.IsMultiScreenEnabled(state)
            && MultiScreenRules.NormalizeScreenKey(state.MultiScreen?.RootMonitorKey) is null
            && HasVisibleRootCards(state);
    }

    public static bool HasVisibleRootCards(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var experience = state.DesktopExperience;

        if (state.InformationWidgets.Count > 0
            && InformationComponentKinds.Any(kind => experience.GetComponent(kind).IsVisible))
        {
            return true;
        }

        if (experience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible
            || experience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible
            || experience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible)
        {
            return true;
        }

        if (experience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible)
        {
            return true;
        }

        if (experience.GetComponent(DesktopComponentKind.Todo).IsVisible
            && state.TodoWidgets.Any(todo => ScreenProfileAccessor.IsPrimary(todo.ScreenKey)))
        {
            return true;
        }

        if (state.NoteWidgets.Any(note => !note.IsHidden && ScreenProfileAccessor.IsPrimary(note.ScreenKey)))
        {
            return true;
        }

        if (state.FileBoxes.Any(box => !box.IsHidden && ScreenProfileAccessor.IsPrimary(box.ScreenKey)))
        {
            return true;
        }

        return false;
    }

    public static RootBindingCandidate? PickBindableScreen(
        AppState state,
        IReadOnlyList<RootBindingCandidate> connected)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(connected);

        RootBindingCandidate? fallback = null;
        foreach (var candidate in connected)
        {
            if (candidate is null
                || !candidate.IsPersistentIdentity
                || !ScreenProfileAccessor.CanBindLegacyRootToScreen(state, candidate.MonitorKey))
            {
                continue;
            }

            if (candidate.IsPrimary)
            {
                return candidate;
            }

            fallback ??= candidate;
        }

        return fallback;
    }

    public static string FormatCandidateDescription(RootBindingCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var roleLabel = candidate.IsPrimary
            ? "主屏"
            : candidate.DisplayIndex > 0 ? $"副屏 {candidate.DisplayIndex}" : "副屏";
        var name = string.IsNullOrWhiteSpace(candidate.DisplayLabel) ? null : candidate.DisplayLabel.Trim();
        return !string.IsNullOrWhiteSpace(name) && !string.Equals(name, roleLabel, StringComparison.Ordinal)
            ? $"{roleLabel}（{name}）"
            : roleLabel;
    }

    public static LegacyRootNoticeEvaluation Evaluate(
        AppState state,
        IReadOnlyList<RootBindingCandidate> connected,
        bool allowAutoShow,
        bool alreadyAutoShown)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(connected);

        if (!ShouldNotify(state))
        {
            return new LegacyRootNoticeEvaluation(
                ShouldNotify: false,
                TrayVisible: false,
                CloseWindow: true,
                AutoShowWindow: false,
                NextAutoShown: alreadyAutoShown,
                Candidate: null,
                CandidateDescription: null);
        }

        var candidate = PickBindableScreen(state, connected);
        var description = candidate is not null ? FormatCandidateDescription(candidate) : null;
        var autoShow = allowAutoShow && !alreadyAutoShown;
        return new LegacyRootNoticeEvaluation(
            ShouldNotify: true,
            TrayVisible: true,
            CloseWindow: false,
            AutoShowWindow: autoShow,
            NextAutoShown: alreadyAutoShown || autoShow,
            Candidate: candidate,
            CandidateDescription: description);
    }
}

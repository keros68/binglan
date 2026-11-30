using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Card rules for the audio-switch card plus the schema v69 step that
/// gives every existing install its single standing card.
/// </summary>
public static class AudioSwitchService
{
    public static AudioSwitchWidgetState CreateDefaultWidget() => new();

    public static void CommitTitle(
        AudioSwitchWidgetState widget,
        string? rawTitle,
        IEnumerable<string>? otherTitles = null)
    {
        widget.Title = WidgetTitleRules.CommitUniqueTitle(
            rawTitle,
            EditableWidgetTitleKind.AudioSwitch,
            otherTitles);
    }

    /// <summary>
    /// Schema v69: installs that predate the audio-switch card gain exactly
    /// one, on the primary screen, shown. Returns how many cards were added.
    /// </summary>
    public static int EnsureDefaultCard(AppState state)
    {
        if (state.AudioSwitchWidgets.Count > 0)
        {
            return 0;
        }
        state.AudioSwitchWidgets.Add(CreateDefaultWidget());
        return 1;
    }
}

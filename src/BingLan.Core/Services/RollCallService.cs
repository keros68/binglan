using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Card rules for the hardware roll-call card plus the schema v68 step that
/// gives every existing install its single standing roll-call card.
/// </summary>
public static class RollCallService
{
    public static RollCallWidgetState CreateDefaultWidget() => new();

    public static void CommitTitle(
        RollCallWidgetState widget,
        string? rawTitle,
        IEnumerable<string>? otherTitles = null)
    {
        widget.Title = WidgetTitleRules.CommitUniqueTitle(
            rawTitle,
            EditableWidgetTitleKind.RollCall,
            otherTitles);
    }

    /// <summary>
    /// Schema v68: installs that predate the roll-call card gain exactly one,
    /// on the primary screen, shown. Returns how many cards were added.
    /// </summary>
    public static int EnsureDefaultCard(AppState state)
    {
        if (state.RollCallWidgets.Count > 0)
        {
            return 0;
        }
        state.RollCallWidgets.Add(CreateDefaultWidget());
        return 1;
    }
}

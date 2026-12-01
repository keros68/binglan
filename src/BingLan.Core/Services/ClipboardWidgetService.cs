using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Card rules for the clipboard-history card plus the schema v78 step
/// that gives every existing install its single standing card.
/// </summary>
public static class ClipboardWidgetService
{
    public static ClipboardWidgetState CreateDefaultWidget() => new();

    public static void CommitTitle(
        ClipboardWidgetState widget,
        string? rawTitle,
        IEnumerable<string>? otherTitles = null)
    {
        widget.Title = WidgetTitleRules.CommitUniqueTitle(
            rawTitle,
            EditableWidgetTitleKind.Clipboard,
            otherTitles);
    }

    /// <summary>
    /// Schema v78: installs that predate the clipboard-history card gain
    /// exactly one, on the primary screen, shown. Returns how many cards
    /// were added.
    /// </summary>
    public static int EnsureDefaultCard(AppState state)
    {
        if (state.ClipboardWidgets.Count > 0)
        {
            return 0;
        }
        state.ClipboardWidgets.Add(CreateDefaultWidget());
        return 1;
    }
}

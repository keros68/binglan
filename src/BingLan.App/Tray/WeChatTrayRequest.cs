using BingLan.App.Dock;
using BingLan.Core.Dock;

namespace BingLan.App.Tray;

internal sealed record WeChatTrayRequest(
    string ExecutablePath, IReadOnlyList<ProcessHierarchyEntry> Hierarchy, TrayPanelEntry? Selection = null)
{
    internal async Task<TrayPanelEntry[]> ReadButtonsAsync(CancellationToken token)
    {
        // Share the tray action gate. A timed-out UI Automation provider can still be
        // running, so another click must not start a second enumeration behind it.
        TrayPanelEntry[] buttons = [];
        try
        {
            await TrayReader.RunActionAsync(cancellation =>
            {
                var live = TrayReader.SelectSnapshotEntries(TrayReader.Read());
                if (live is not null && !cancellation.IsCancellationRequested)
                    buttons = TrayIconArtwork.ReadWeChatButtons(live, this);
                return Task.FromResult("read");
            }, token, TimeSpan.FromSeconds(2));
            return buttons;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        catch (Exception exception) when (TrayAccessibleIcons.IsRecoverableAccessibilityFailure(exception)
            || exception is System.Windows.Automation.ElementNotAvailableException) { return []; }
    }

    internal bool Verify(TrayPanelEntry displayed, TrayEntry live, TrayEntry[] buttons, IReadOnlySet<uint> target)
    {
        // Explorer can recycle a button while a menu is open. Bind to this Explorer,
        // the same account processes (including creation times) and the live button.
        if (displayed.Source != live.Source || displayed.Name != live.Name) return false;
        var current = WindowCommandService.RunningProcessHierarchy(ExecutablePath);
        var roots = Hierarchy.Where(entry => entry.ParentProcessId == 0).ToHashSet();
        if (!roots.SetEquals(current.Where(entry => entry.ParentProcessId == 0))) return false;
        if (displayed.OwnerProcessId == 0 ? Selection is null : !target.Contains(displayed.OwnerProcessId)) return false;
        var fresh = TrayIconArtwork.ReadWeChatButtons(buttons, this);
        if (Selection is null && fresh.Count(entry => target.Contains(entry.OwnerProcessId)) != 1) return false;
        return fresh.Any(entry => entry.Identity == displayed.Identity && entry.OwnerProcessId == displayed.OwnerProcessId);
    }
}

using BingLan.App.Dock;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;

namespace BingLan.App.Tray;

/// <summary>One click, one set of tray candidates for both direct activation and the picker.</summary>
internal sealed class TrayAppRequest(
    TrayAppProfile profile, string executablePath, IReadOnlyList<ProcessHierarchyEntry> hierarchy, uint preferredPid)
{
    internal TrayAppProfile Profile => profile;
    internal string ExecutablePath => executablePath;
    internal IReadOnlyList<ProcessHierarchyEntry> Hierarchy => hierarchy;
    internal bool UsesClassicTray { get; } = ClassicTrayOverflow.IsSupported;
    internal bool FoundWhileHidden { get; private set; }
    internal uint ClassicTargetPid { get; private set; }
    internal TrayPanelEntry[] Buttons { get; private set; } = [];
    private bool _manualOnly;
    private uint[]? _classicIconIds;
    internal uint[] ClassicIconIds => _classicIconIds ??= TrayIconArtwork.ReadClassicIconIds(executablePath);

    internal async Task FindButtonsAsync(IReadOnlySet<uint>? target, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        ClassicTargetPid = target?.Contains(preferredPid) == true ? preferredPid : 0;
        var directClassic = UsesClassicTray && target is not null;
        if (directClassic && !ClassicTrayOverflow.CanOpen(token)) return;
        // Windows 11 can expose a legacy toolbar alongside a live XAML tray.
        // Read the registrations before asking Explorer to show the taskbar.
        if (UsesClassicTray && target is not null && Taskbar.TrayOverflowController.IsSupported)
        {
            using var input = await Services.ShellSurfaceService.PrepareHiddenTaskbarInputAsync();
            if (input is { Ready: true })
            {
                var read = await ReadButtonsAsync(token, TrayReader.NewRegistrationDeadline());
                // A failed provider can be retried on the visible surface once its worker exits.
                if (!read && (token.IsCancellationRequested || TrayReader.IsActionInProgress)) return;
                if (read && UniqueButton(target) is not null)
                {
                    FoundWhileHidden = true;
                    return;
                }
            }
        }
        if (directClassic && !ClassicTrayOverflow.CanOpen(token)) return;
        using var taskbar = directClassic ? await ClassicTrayOverflow.PrepareTaskbarAsync(token) : null;
        if (token.IsCancellationRequested || taskbar is { Ready: false }) return;
        var deadline = UsesClassicTray ? TrayReader.NewRegistrationDeadline() : long.MaxValue;
        if (!await ReadButtonsAsync(token, deadline)) return;
        // A classic hidden icon may have no rectangle until Explorer shows the overflow.
        if (UsesClassicTray && target is not null && UniqueButton(target) is null
            && (Buttons.Length < TrayAppRevealRules.CountRootInstances(hierarchy) || MissingTarget(target))
            && await ClassicTrayOverflow.TryOpenAsync(token))
        {
            // Opening the overflow makes new registrations visible. The read and its
            // single layout retry share a fresh deadline for this surface.
            deadline = TrayReader.NewRegistrationDeadline();
            if (!await ReadButtonsAsync(token, deadline)) return;
            // The popup can be visible before Explorer has positioned its buttons.
            if (MissingTarget(target) && !token.IsCancellationRequested
                && Environment.TickCount64 < deadline && ClassicTrayOverflow.IsVisible)
            {
                Services.RuntimeDiagnostics.RecordDetail("Dock.Wake", $"path=ClassicRetry buttons={Buttons.Length} targetMissing=true");
                try { await Task.Delay(TrayAppRevealRules.DirectTrayWakeRetryDelay, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                if (Environment.TickCount64 < deadline && ClassicTrayOverflow.IsVisible)
                    await ReadButtonsAsync(token, deadline);
            }
        }
    }

    private bool MissingTarget(IReadOnlySet<uint> target) =>
        TrayAppRevealRules.MissingClassicTarget(Buttons.Select(button => button.OwnerProcessId), target);

    private async Task<bool> ReadButtonsAsync(CancellationToken token, long deadline)
    {
        // A timed-out UI Automation provider can still be running. Publish only a completed read.
        TrayPanelEntry[] buttons = [];
        try
        {
            var result = await TrayReader.RunActionAsync((cancellation, progress) =>
            {
                if (UsesClassicTray)
                    buttons = ClassicTrayOverflow.ReadAppButtons(this, cancellation, progress);
                else if (TrayReader.SelectSnapshotEntries(TrayReader.Read()) is { } live
                    && !cancellation.IsCancellationRequested)
                    buttons = TrayIconArtwork.ReadAppButtons(live, this);
                return Task.FromResult("read");
            }, token, TimeSpan.FromSeconds(2), deadline);
            if (result == "read" && !token.IsCancellationRequested)
            {
                Buttons = buttons;
                _manualOnly = false;
                return true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (TrayAccessibleIcons.IsRecoverableAccessibilityFailure(exception)
            || exception is System.Windows.Automation.ElementNotAvailableException) { }
        // Keep the last complete list for the picker. A manual selection is checked
        // against live registrations again before it can be invoked.
        _manualOnly = true;
        return false;
    }

    internal TrayPanelEntry? UniqueButton(IReadOnlySet<uint> target) => _manualOnly ? null : Select(Buttons, target);

    private TrayPanelEntry? Select(TrayPanelEntry[] buttons, IReadOnlySet<uint> target)
    {
        var candidates = buttons.Select((entry, index) =>
            new TrayAttentionCandidate(index, entry.OwnerProcessId, entry.ExecutablePath)).ToArray();
        var index = TrayAppRevealRules.SelectTrayButton(candidates, target, preferredPid);
        return index >= 0 ? buttons[index] : null;
    }

    internal HashSet<uint> InstanceFor(TrayPanelEntry icon) =>
        icon.OwnerProcessId != 0 ? TrayAppRevealRules.InstanceProcessIdsFor(hierarchy, icon.OwnerProcessId)
            : hierarchy.Where(entry => entry.IsIdentityVerified).Select(entry => entry.ProcessId).ToHashSet();

    internal bool HasSameInstances(uint owner)
    {
        var (current, ownershipComplete) = WindowCommandService.RunningProcessHierarchy(executablePath);
        if (!ownershipComplete) return false;
        var roots = hierarchy.Where(entry => entry.ParentProcessId == 0).ToHashSet();
        return roots.SetEquals(current.Where(entry => entry.ParentProcessId == 0))
            && (owner == 0 || hierarchy.Any(entry => entry.ProcessId == owner && current.Contains(entry)));
    }

    internal bool Verify(TrayPanelEntry displayed, TrayEntry live, TrayEntry[] buttons,
        IReadOnlySet<uint> target, bool userSelected)
    {
        // Explorer may recycle a button while the menu is open. Never switch to a sibling.
        if (displayed.Source != live.Source || displayed.Name != live.Name
            || !HasSameInstances(displayed.OwnerProcessId)) return false;
        if (displayed.OwnerProcessId == 0 ? !userSelected : !target.Contains(displayed.OwnerProcessId)) return false;
        var fresh = TrayIconArtwork.ReadAppButtons(buttons, this);
        return VerifyButtons(displayed, fresh, target, userSelected);
    }

    internal bool VerifyButtons(TrayPanelEntry displayed, TrayPanelEntry[] fresh, IReadOnlySet<uint> target, bool userSelected)
    {
        return (userSelected || Select(fresh, target)?.Identity == displayed.Identity)
            && fresh.Any(entry => entry.Identity == displayed.Identity && entry.OwnerProcessId == displayed.OwnerProcessId);
    }
}

using BingLan.Core.Models;

namespace BingLan.Core.Dock;

/// <summary>
/// A user placement belongs to a desktop and monitor combination. The geometry suffix
/// selects exact pixel restoration; other resolutions use the saved work area.
/// </summary>
public static class DisplayLayoutRules
{
    /// <summary>Limit for legacy geometry-only entries. Physical profiles have their own identities.</summary>
    public const int MaximumRememberedLayouts = 12;

    public static string Key(IEnumerable<(PixelRect Bounds, uint Dpi)> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        return string.Join(
            ';',
            monitors
                .OrderBy(monitor => monitor.Bounds.Left)
                .ThenBy(monitor => monitor.Bounds.Top)
                .Select(monitor =>
                    $"{monitor.Bounds.Left},{monitor.Bounds.Top},{monitor.Bounds.Right},{monitor.Bounds.Bottom}@{monitor.Dpi}"));
    }

    private static string ProfileOf(string layout)
    {
        var separator = layout.IndexOf('|');
        return separator > 0 ? layout[..separator] : layout;
    }

    private static string? LegacyKey(string layout)
    {
        var slash = layout.LastIndexOf('/');
        return slash > 0 && layout.Contains(":local:", StringComparison.Ordinal) ? layout[(slash + 1)..] : null;
    }

    // Legacy positions lack an owner. After an explicit move they could restore
    // the card onto its previous monitor. Other physical desktops stay intact.
    internal static void ClearLegacyPositions(WindowPlacement placement) =>
        placement.DisplayLayouts.RemoveAll(entry => entry?.Layout?.Contains('|') != true);

    public static void Remember(WindowPlacement placement, string layout, PixelRect bounds, DisplayProfile? profile = null)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (string.IsNullOrEmpty(layout) || !bounds.HasArea)
        {
            return;
        }

        var layouts = placement.DisplayLayouts ??= [];
        var key = ProfileOf(layout);
        var legacyKey = LegacyKey(layout);
        layouts.RemoveAll(entry => string.IsNullOrEmpty(entry?.Layout) || entry.Layout == legacyKey
            || ProfileOf(entry.Layout) == key);
        layouts.Add(new DisplayLayoutPlacement
        {
            Layout = layout,
            Source = profile?.LayoutKey == layout ? SourceOf(profile, bounds) : null,
            Left = bounds.Left,
            Top = bounds.Top,
            Right = bounds.Right,
            Bottom = bounds.Bottom
        });
        TrimLegacyHistory(layouts);
    }

    private static void TrimLegacyHistory(List<DisplayLayoutPlacement> layouts)
    {
        if (layouts.Count <= MaximumRememberedLayouts) return;
        var excess = layouts.Count(entry => !entry.Layout.Contains('|')) - MaximumRememberedLayouts;
        if (excess > 0)
            layouts.RemoveAll(entry => !entry.Layout.Contains('|') && excess-- > 0);
    }

    private static DisplayLayoutSource? SourceOf(DisplayProfile profile, PixelRect bounds)
    {
        if (profile.FindScreen(bounds) is not { } screen || !screen.WorkingArea.HasArea) return null;
        var work = screen.WorkingArea;
        return new(screen.Id, work.Left, work.Top, work.Right, work.Bottom, screen.Dpi);
    }

    // Ordinary saves can initialise a screen once. They must never promote an OS move,
    // a temporary resolution, or a reserved-edge correction to a new user position.
    public static void Capture(WindowPlacement placement, DisplayProfile profile, PixelRect bounds)
    {
        if (!bounds.HasArea || profile.LayoutKey.Length == 0) return;
        var layouts = placement.DisplayLayouts ??= [];
        var saved = layouts.LastOrDefault(entry => entry?.Layout == profile.LayoutKey);
        if (saved is null)
        {
            var current = FindProfile(placement, profile.Key);
            // Claim each v82 position once, preserving its original pixels and extension data.
            // Only imported resolutions may coexist until the first explicit user edit.
            if (profile.HasReliableIdentity && current?.IsAutomatic != false
                && layouts.LastOrDefault(entry => entry?.Layout == profile.GeometryKey) is { } legacy
                && profile.FindScreen(BoundsOf(legacy)) is { } source
                && (!profile.Independent || source == profile.FindScreen(bounds)))
            {
                legacy.Layout = profile.LayoutKey;
                legacy.IsAutomatic = true;
                saved = legacy;
            }
            else if (current is not null)
            {
                saved = current;
            }
            else
            {
                if (profile.FindScreen(bounds) is null) return;
                Remember(placement, profile.LayoutKey, bounds, profile);
                layouts[^1].IsAutomatic = true;
                return;
            }
        }
        if (saved.Layout == profile.LayoutKey)
            saved.Source ??= SourceOf(profile, BoundsOf(saved));
        // The last local entry is the last desktop used, even when no card was dragged.
        if (!ReferenceEquals(layouts[^1], saved))
        {
            layouts.Remove(saved);
            layouts.Add(saved);
        }
    }

    private static DisplayLayoutPlacement? FindProfile(WindowPlacement placement, string key) =>
        placement.DisplayLayouts?.LastOrDefault(entry => !string.IsNullOrEmpty(entry?.Layout)
            && ProfileOf(entry.Layout) == key);

    private static PixelRect BoundsOf(DisplayLayoutPlacement entry) =>
        new(entry.Left, entry.Top, entry.Right, entry.Bottom);

    public static PixelRect? Project(WindowPlacement placement, DisplayProfile profile, string? requiredScreenId = null)
    {
        var entry = placement.DisplayLayouts?.LastOrDefault(candidate => candidate?.Layout == profile.LayoutKey)
            ?? FindProfile(placement, profile.Key);
        // A new screen may start from the latest local layout, even after a restart.
        // An RDP window must never be the source of a new local desktop.
        var localMode = profile.Independent ? "independent:local:" : "shared:local:";
        entry ??= placement.DisplayLayouts?.LastOrDefault(candidate =>
            candidate?.Source is not null && candidate.Layout?.StartsWith(localMode, StringComparison.Ordinal) == true);
        if (entry?.Source is not { } source) return null;
        return profile.Project(source.ScreenId, BoundsOf(entry),
            new PixelRect(source.Left, source.Top, source.Right, source.Bottom), source.Dpi, requiredScreenId);
    }

    // A hidden card may have no HWND. Its saved corner is already in physical pixels.
    public static PixelRect? RememberEditedSize(WindowPlacement placement, DisplayProfile profile,
        PixelRect? liveBounds, PixelRect? ownerBounds, PixelRect? displacedFrom = null)
    {
        var owner = ownerBounds is null ? null : profile.Screens.FirstOrDefault(s => s.Bounds == ownerBounds);
        if (ownerBounds is not null && owner is null) return null;
        liveBounds = displacedFrom ?? liveBounds;
        if (liveBounds is not { HasArea: true } || (owner is not null && !owner.Bounds.Intersects(liveBounds.Value)))
        {
            liveBounds = TryRecall(placement, profile.LayoutKey, out var saved)
                && (owner is null || owner.Bounds.Intersects(saved))
                ? saved : Project(placement, profile, owner?.Id);
            if (owner is not null)
                liveBounds ??= ScreenProfileAccessor.ResolveMonitorLocalBounds(placement, owner.WorkingArea, owner.Dpi);
        }
        var screen = owner ?? profile.FindScreen(liveBounds ?? default)
            ?? profile.Screens.FirstOrDefault(s => s.IsPrimary);
        if (screen is null) return null;
        var scale = ScreenProfileAccessor.ResolveScale(screen.Dpi);
        var left = liveBounds?.Left ?? (int)Math.Round(placement.Left * scale);
        var top = liveBounds?.Top ?? (int)Math.Round(placement.Top * scale);
        var bounds = new PixelRect(left, top, left + (int)Math.Round(placement.Width * scale),
            top + (int)Math.Round(placement.Height * scale));
        Remember(placement, profile.LayoutKey, bounds, profile);
        return bounds;
    }

    // Independent desktops gather only within their own work area. Exact restores
    // reserve space and keep even deliberately overlapping user positions.
    public static IReadOnlyList<PixelRect> GatherOnMonitor(
        IReadOnlyList<(WindowPlacement Placement, PixelRect Bounds)> cards, string layout, PixelRect workArea)
    {
        var targets = cards.Select(card => card.Bounds).ToArray();
        if (!workArea.HasArea) return targets;
        var reserved = new List<PixelRect>();
        var arrivals = new List<int>();
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            if (TryRecall(card.Placement, layout, out var exact) && exact.Intersects(workArea))
                reserved.Add(card.Bounds);
            else
                arrivals.Add(i);
        }
        if (arrivals.Count == 0) return targets;
        var gathered = DisplayArrivalRules.Gather(arrivals.Select(i => targets[i]).ToArray(),
            [workArea], workArea, reserved);
        for (var i = 0; i < arrivals.Count; i++)
            targets[arrivals[i]] = gathered[i];
        return targets;
    }

    /// <summary>Apply a preset or reset on this desktop without replacing the other arrangements.</summary>
    public static void ApplyPresetPlacement(
        DesktopComponentState component, WindowPlacement preset, string? currentLayout)
    {
        var history = component.Placement.DisplayLayouts;
        if (history is { Count: > 0 })
        {
            var legacyKey = string.IsNullOrEmpty(currentLayout) ? null : LegacyKey(currentLayout);
            preset.DisplayLayouts = history
                .Where(entry => !string.IsNullOrEmpty(entry?.Layout)
                    && entry.Layout != legacyKey
                    && (string.IsNullOrEmpty(currentLayout) || ProfileOf(entry.Layout) != ProfileOf(currentLayout)))
                .Concat(preset.DisplayLayouts)
                .ToList();
            TrimLegacyHistory(preset.DisplayLayouts);
        }
        component.Placement = preset;
    }

    public static bool TryRecall(WindowPlacement placement, string layout, out PixelRect bounds)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var entry = placement.DisplayLayouts?.LastOrDefault(candidate => candidate?.Layout == layout);
        if (entry is null && LegacyKey(layout) is { } legacyKey
            && FindProfile(placement, ProfileOf(layout))?.IsAutomatic != false)
        {
            entry = placement.DisplayLayouts?.LastOrDefault(candidate => candidate?.Layout == legacyKey);
        }
        bounds = entry is null ? default : BoundsOf(entry);
        return entry is not null && bounds.HasArea;
    }
}

using BingLan.App.Dock;
using BingLan.App.Windows;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void ApplyMotionPreference()
    {
        var motion = _powerMonitor?.EnergySaving == true ? MotionLevel.Off : _state.Style.Motion;
        IceBlueDockWindow.Motion = motion;
        CardMotionAnimator.Motion = motion;
    }

    private void UpdateWallpaperService()
    {
        if (_isExiting) return;
        var frosted = _state.Style is { CardBacking: CardBacking.Frosted, Glass: not GlassMode.Clear };
        Services.WallpaperFrostService.SetEnabled(frosted,
            sampleInk: _state.Style.TextInk == TextInk.Auto
                && (frosted || _windows.Any(window => window.SupportsWallpaperInk && window.IsLoaded)));
    }

    // Card spacing, grid alignment and dock motion are read when a card is dragged or an
    // icon hovered, so they take effect at once; the card shadow is redrawn on every open card.
    private void ApplyStyleSettings()
    {
        WidgetWindowBase.CardSpacingDip = _state.Style.CardSpacing;
        WidgetWindowBase.GridSnapEnabled = _state.Style.GridSnap;
        WidgetWindowBase.LitRimEnabled = _state.Style.LitRim;
        UpdateWallpaperService();
        ApplyItemSurface();
        ApplyMotionPreference();
        // The constructor runs this before the dock exists; the dock reads the settings itself
        // when it first applies, so there is nothing to refresh yet.
        if (_dock is not null && _state.Dock.IsEnabled && _state.Dock.HoverMagnification)
        {
            _dock.Apply();
        }
        foreach (var window in _windows)
        {
            window.ApplyStyle(_state.Style);
        }
    }

    /// <summary>
    /// Gives every card the shared material chosen in the settings. It overwrites each
    /// card's own colours once; a card can still be adjusted on its own afterwards.
    /// </summary>
    private void ApplyGlass()
    {
        var style = _state.Style;
        if (style.Glass == GlassMode.Clear && style.CardShadow == CardShadow.None)
        {
            // Text straight on the wallpaper needs a shadow to stay readable.
            style.CardShadow = CardShadow.Soft;
        }

        ApplyStyleSettings();
        var glass = DesktopStyleRules.Appearance(style);
        ApplyItemSurface();
        foreach (var component in _state.DesktopExperience.Components)
        {
            DesktopStyleRules.ApplySharedComponentLook(
                component,
                _lastAppliedStyle,
                style,
                QuickPlacesWindow.ClearBarOpacity);
        }

        var openWindowAppearances = new HashSet<WidgetAppearanceState>(ReferenceEqualityComparer.Instance);
        var openNotes = new HashSet<NoteWidgetState>(ReferenceEqualityComparer.Instance);
        foreach (var window in _windows.Where(window => window is TodoWidgetWindow or FileBoxWindow or NoteWidgetWindow))
        {
            openWindowAppearances.Add(window.WidgetAppearance);
            if (window is FileBoxWindow openFileBox)
            {
                foreach (var tab in openFileBox.Tabs)
                {
                    openWindowAppearances.Add(tab.Appearance);
                }
            }
            var nextTextColor = DesktopStyleRules.ResolveTransitionTextColor(
                window.WidgetAppearance.TextColor,
                _lastAppliedStyle,
                style);
            window.SetWidgetBackgroundColor(glass.BackgroundColor);
            window.SetWidgetBackgroundOpacity(glass.BackgroundOpacity);
            window.SetWidgetHeaderColor(glass.HeaderColor);
            window.SetWidgetHeaderOpacity(glass.HeaderOpacity);
            window.SetWidgetTextColor(nextTextColor);
            window.ApplyStyle(style);
            if (window is NoteWidgetWindow note)
            {
                openNotes.Add(note.State);
                note.SetBodyColor(DesktopStyleRules.ResolveTransitionTextColor(
                    note.State.BodyTypography.Color,
                    _lastAppliedStyle,
                    style));
            }
        }
        foreach (var todoState in _state.TodoWidgets)
        {
            if (!openWindowAppearances.Contains(todoState.Appearance))
            {
                DesktopStyleRules.ApplySharedCardLook(todoState.Appearance, _lastAppliedStyle, style);
            }
        }
        foreach (var boxState in _state.FileBoxes)
        {
            if (!openWindowAppearances.Contains(boxState.Appearance))
            {
                DesktopStyleRules.ApplySharedCardLook(boxState.Appearance, _lastAppliedStyle, style);
            }
        }
        foreach (var noteState in _state.NoteWidgets)
        {
            if (!openWindowAppearances.Contains(noteState.Appearance))
            {
                DesktopStyleRules.ApplySharedCardLook(noteState.Appearance, _lastAppliedStyle, style);
            }
            if (!openNotes.Contains(noteState))
            {
                noteState.BodyTypography.Color = DesktopStyleRules.ResolveTransitionTextColor(
                    noteState.BodyTypography.Color,
                    _lastAppliedStyle,
                    style);
            }
        }
        ApplyGlassToSecondaryProfiles(_lastAppliedStyle, style);
        ApplyDesktopExperienceWithSave(_state.DesktopExperience, saveImmediate: false);
        _lastAppliedStyle = style.Clone();
    }

    // Rows inside cards (to-dos, the weather and performance panels) and the dock take the
    // shared material; a clear desktop has no row surface and a dock of icons only.
    private void ApplyItemSurface()
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            return;
        }
        var resources = System.Windows.Application.Current.Resources;
        var rendered = DesktopStyleRules.ResolveRenderedCard(_state.Style);
        resources["WidgetItemSurfaceBrush"] = Brush(rendered.ItemSurfaceColor);
        resources["WidgetNoteBodySurfaceBrush"] = Brush(rendered.NoteBodySurfaceColor);
        resources["WidgetSubtleControlBrush"] = Brush(rendered.SubtleControlColor);
        resources["WidgetControlBrush"] = Brush(rendered.ControlColor);
        var dock = DesktopStyleRules.Dock(_state.Style, _state.Dock);
        var dockAdaptive = BarAdaptiveInkRules.ResolveDockAdaptiveColors(dock, sampledBackdrop: null, previousUseDarkInk: null);
        resources["DockSurfaceBrush"] = Brush(dock.Surface);
        resources["DockSurfaceBorderBrush"] = Brush(dock.Border);
        resources["DockDividerBrush"] = Brush(dockAdaptive.Divider);
        resources["DockRunningDotBrush"] = Brush(dock.RunningDot);
        FloatingGlassPalette.Apply(resources, dock);
        _dock?.RefreshAdaptiveAppearance();
        _topBar?.RefreshAppearance();
        _launcherPanel?.ApplyAppearance();
        resources["PerformanceAccentBrush"] = Brush("#F5" + _state.Style.AccentColor.TrimStart('#'));
        // A whisper of the accent colour behind an entry whose deadline is due soon.
        resources["TodoDueSoonBrush"] = Brush("#26" + _state.Style.AccentColor.TrimStart('#'));

        static System.Windows.Media.SolidColorBrush Brush(string value)
        {
            var brush = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!);
            brush.Freeze();
            return brush;
        }
    }

    private void ApplyStyle()
    {
        ApplyStyleSettings();
        ScheduleSave();
    }
}

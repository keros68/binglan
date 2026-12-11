using System.IO;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private int _residentCatalogVersion;

    /// <summary>
    /// Creates, updates or closes the primary screen's resident overview card. When the
    /// component is off no window exists and no icons are held.
    /// </summary>
    private void ApplyResidentLauncherCard()
    {
        var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher);
        var window = _windows.OfType<ResidentLauncherWindow>().FirstOrDefault(win => !IsSecondaryWindow(win));

        if (!component.IsVisible)
        {
            if (window is not null)
            {
                Capture(window);
                _windows.Remove(window);
                _windowsHiddenFromTray.Remove(window);
                if (!window.IsClosingOrClosed)
                {
                    window.CanClose = true;
                    using (window.SuppressPlacementCapture())
                    {
                        window.Close();
                    }
                }
            }
            return;
        }

        if (!CanPresentRootWidgets)
        {
            window?.HideFromApp();
            return;
        }

        if (window is null)
        {
            SanitizeRootPlacement(component.Placement);
            window = CreateResidentLauncherWindow();
        }
        window.ApplyComponent(component);
        window.ApplyPlacement(component.Placement, component.IsLocked);
        ShowRootWindow(window);
    }

    private ResidentLauncherWindow CreateResidentLauncherWindow()
    {
        var window = new ResidentLauncherWindow { ShowInTaskbar = false };
        Wire(window);
        window.ApplyPreferences(_state.LauncherPreferences.Resident);
        window.SetFullCardAvailable(_state.LauncherEnabled);
        window.LaunchRequested += entry => LaunchFromResidentLauncher(entry);
        window.LocateRequested += entry => OpenLauncherTarget(entry, locate: true);
        window.RunAsAdministratorRequested += RunLauncherTargetAsAdministrator;
        window.RefreshRequested += () => _ = RefreshResidentLaunchersAsync(rescanApps: true);
        window.OpenFullCardRequested += ToggleLauncherPanel;
        window.SelectedChipChanged += _ => ScheduleSave();
        window.CategoryChangeRequested += ChangeResidentAppCategory;
        _windows.Add(window);
        // A secondary screen's card is created by the multi-screen host; give it data as well.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _ = RefreshResidentLaunchersAsync());
        return window;
    }

    private void LaunchFromResidentLauncher(LauncherPanelEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Candidate.Path))
        {
            _state.LauncherPreferences.RecordOpen(entry.Candidate.Path);
            ScheduleSave();
        }
        ShellLauncher.AllowLaunchedForeground();
        OpenLauncherTarget(entry, locate: false);
    }

    /// <summary>
    /// Rebuilds every resident card's app list from the overview card's snapshot. Runs when a
    /// card appears, when the pop-up card closes (groups, hidden apps and categories may have
    /// changed there), when launcher settings change, and on the card's own "刷新" command.
    /// </summary>
    private async Task RefreshResidentLaunchersAsync(bool rescanApps = false)
    {
        if (_isExiting || _exitRequested || !_windows.OfType<ResidentLauncherWindow>().Any())
        {
            return;
        }
        var version = ++_residentCatalogVersion;
        if (rescanApps)
        {
            _launcherApps = null;
        }
        try
        {
            var snapshot = await ReadLauncherSnapshotAsync();
            var overrides = new Dictionary<string, LauncherAppCategory>(_state.LauncherAppCategoryOverrides, StringComparer.Ordinal);
            var preferences = _state.LauncherPreferences;
            var groups = _state.LauncherGroups.ToArray();
            var catalog = await Task.Run(() => ResidentLauncherCatalog.Build(snapshot, overrides, preferences, groups));
            if (version != _residentCatalogVersion || _isExiting || _exitRequested)
            {
                return;
            }
            var openCounts = new Dictionary<string, int>(preferences.OpenCounts, StringComparer.OrdinalIgnoreCase);
            foreach (var window in _windows.OfType<ResidentLauncherWindow>().Where(win => !win.IsClosingOrClosed))
            {
                window.SetCatalog(catalog, groups, openCounts);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            StartupLog.WriteCrash("WidgetCoordinator.RefreshResidentLaunchers", exception);
        }
    }

    /// <summary>
    /// Moves an app to a category from a resident card, or back to automatic sorting. The same
    /// overrides drive the pop-up overview card, so both show the change.
    /// </summary>
    private void ChangeResidentAppCategory(ResidentApp app, LauncherAppCategory? category)
    {
        var overrides = _state.LauncherAppCategoryOverrides;
        foreach (var key in app.Keys)
        {
            overrides.Remove(key);
        }
        if (category is { } chosen)
        {
            overrides[app.Entry.Key] = chosen;
        }
        ScheduleSave();
        _ = RefreshResidentLaunchersAsync();
    }

    /// <summary>Pushes changed grid settings or the overview card switch to every resident card; the app list is kept.</summary>
    private void ApplyResidentLauncherPreferences()
    {
        foreach (var window in _windows.OfType<ResidentLauncherWindow>().Where(win => !win.IsClosingOrClosed))
        {
            window.ApplyPreferences(_state.LauncherPreferences.Resident);
            window.SetFullCardAvailable(_state.LauncherEnabled);
        }
    }
}

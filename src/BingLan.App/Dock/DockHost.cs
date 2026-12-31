using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Dock;

/// <summary>
/// Owns the enabled dock surfaces for the app lifetime. Each surface releases its
/// reserved work area when its display is disabled or disconnected.
/// </summary>
internal sealed class DockHost : IDisposable
{
    private readonly DockState _state;
    private readonly DesktopStyleState _style;
    private readonly Action _stateChanged;
    private readonly Action _openSettings;
    private readonly Action<string> _notify;
    private readonly Dictionary<string, IceBlueDockWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly DockRuntime _runtime = new();
    private readonly ElevatedWindowHelperClient _elevatedHelper = new();
    private bool _lastAllowElevatedWindowControl;
    private bool _suppressed;
    private bool _sessionLocked;

    internal DockHost(
        DockState state,
        DesktopStyleState style,
        Action stateChanged,
        Action openSettings,
        Action<string> notify)
    {
        _state = state;
        _style = style;
        _stateChanged = stateChanged;
        _openSettings = openSettings;
        _notify = notify;
        _lastAllowElevatedWindowControl = state.AllowElevatedWindowControl;
    }

    internal event Action? ShellRecovered;

    internal event Action? ExplorerNotified;

    internal event Action? ShowDesktopTriggered;

    internal event Action? AppSettingsRequested;

    internal event Action? LauncherRequested;

    internal Func<IReadOnlyList<(Guid Id, string Title)>>? ReadFileBoxes { get; set; }

    internal Func<Guid, string, Task<string>>? SendToFileBox { get; set; }

    internal Func<nint, nint>? ResolvePanelForeground { get; set; }
    internal Func<MonitorSnapshot, int?>? ResolveTopBarReservedBottomPx { get; set; }

    internal string? DescribeLayout(nint monitor) =>
        _windows.Values.Select(window => window.DescribeLayout(monitor)).FirstOrDefault(layout => layout is not null);

    internal int? GetBottomDockTopForMonitor(MonitorSnapshot monitor) =>
        GetBottomDockTopForMonitor(monitor, forSpectrum: false);

    internal int? GetSpectrumAnchor(MonitorSnapshot monitor) =>
        GetBottomDockTopForMonitor(monitor, forSpectrum: true);

    private int? GetBottomDockTopForMonitor(MonitorSnapshot monitor, bool forSpectrum)
    {
        foreach (var window in _windows.Values)
        {
            if (window.GetBottomDockTopForMonitor(monitor, forSpectrum) is { } top)
            {
                return top;
            }
        }
        return null;
    }
    internal Func<nint, bool>? TryOpenTrayForApplication { get; set; }
    internal Func<nint, IReadOnlySet<uint>?, bool>? TryOpenTrayWithAttention { get; set; }
    internal Func<bool>? CanRevealHiddenTaskbar { get; set; }
    internal Func<bool>? IsTemporaryTaskbarRevealActive { get; set; }
    internal Func<nint, Task<bool>>? TryRevealHiddenTaskbarAsync { get; set; }
    internal bool IsInteractiveQa { get; set; }

    internal Func<bool> IsLauncherEnabled { get; set; } = () => true;
    internal IDockControlCenterServices? ControlCenterServices { get; set; }

    /// <summary>Raised after every <see cref="Apply"/>, so shared services can follow the widgets' switches.</summary>
    internal event Action? Applied;

    internal event Action? DockPlacementChanged;

    /// <summary>The shared performance sampler the CPU and network speed widgets listen to.</summary>
    internal BingLan.Core.Services.IPerformanceSamplingService? PerformanceSampler { get; set; }

    internal event Action? SamplingDemandChanged;

    internal bool HasOpenPerformanceDetails => _windows.Values.Any(window => window.HasOpenPerformanceDetails);

    internal bool HasVisiblePerformance => _windows.Values.Any(window => window.HasVisiblePerformanceDemand);

    internal bool HasWindows => _windows.Count > 0;
    internal Func<bool>? ShouldDeferTrayClose { get; set; }
    internal bool IsCloseDeferred { get; private set; }
    internal bool HasTrayEntry => !IsCloseDeferred && _state.ShowControlCenterButton
        && _windows.Values.Any(window => window.HasTrayEntry);

    internal Func<IReadOnlyDictionary<string, ScreenSurfacePreferences>?>? ReadScreenPreferences { get; set; }
    internal Func<string, ScreenSurfacePreferences?>? GetOrCreateScreenPreferences { get; set; }

    internal IEnumerable<nint> ActiveDesktopHandles() =>
        _windows.Values.SelectMany(window => window.ActiveDesktopHandles());

    internal void EnsureAboveDesktop()
    {
        foreach (var window in _windows.Values.ToArray()) window.EnsureAboveDesktop();
    }

    internal void RefreshAdaptiveAppearance()
    {
        foreach (var window in _windows.Values.ToArray()) window.RefreshAdaptiveAppearance();
    }

    internal void RefreshForegroundStates()
    {
        foreach (var window in _windows.Values.ToArray()) window.RefreshForegroundState();
    }

    internal void SetSessionLocked(bool locked)
    {
        _sessionLocked = locked;
        _runtime.SetPaused(locked);
        foreach (var window in _windows.Values.ToArray()) window.SetSessionLocked(locked);
    }

    internal bool IsSuppressed => _suppressed;

    internal bool HasAttention => _windows.Values.Any(window => window.HasAttention);

    internal HashSet<uint> CollectAttentionProcessIds()
    {
        var pids = new HashSet<uint>();
        foreach (var window in _windows.Values.ToArray())
        {
            pids.UnionWith(window.ActiveAttentionProcessIds());
        }
        return pids;
    }

    internal bool IsRunningOnMonitor(string monitorKey) => _windows.ContainsKey(monitorKey);

    internal bool IsVisibleOnMonitor(string monitorKey) =>
        _windows.TryGetValue(monitorKey, out var window) && window.ActiveDesktopHandles().Any();

    internal bool IsElevatedHelperRunning => _elevatedHelper.IsRunning;

    internal void SetSuppressed(bool suppressed)
    {
        if (_suppressed == suppressed)
        {
            return;
        }
        _suppressed = suppressed;
        Apply();
    }

    internal void Apply()
    {
        try
        {
            ApplyWindows();
        }
        finally
        {
            Applied?.Invoke();
        }
    }

    private void ApplyWindows()
    {
        IsCloseDeferred = false;
        SyncElevatedHelperPolicy();
        if (_suppressed)
        {
            Close();
            return;
        }

        try
        {
            var preferences = ReadScreenPreferences?.Invoke();
            var targets = SurfaceMonitorTargetResolver.ResolveTargets(
                _state.MonitorKey, _state.IsEnabled,
                preferences, screen => screen.DockEnableMode);
            // Keep the last tray button usable until Explorer's taskbar has been restored.
            if ((targets.Count == 0 || !_state.ShowControlCenterButton)
                && _windows.Values.Any(window => window.HasTrayEntry) && ShouldDeferTrayClose?.Invoke() == true)
            {
                IsCloseDeferred = true;
                return;
            }
            _runtime.SetMonitorTracking(targets.Any(target => target.Preferences?.DockOnlyThisScreen == true));
            var activeKeys = targets.Select(target => target.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in _windows.Keys.Where(key => !activeKeys.Contains(key)).ToArray())
            {
                Close(key);
            }
            foreach (var target in targets)
            {
                try
                {
                    if (!_windows.TryGetValue(target.Key, out var window))
                    {
                        Open(target, preferences is not null);
                    }
                    else
                    {
                        window.ScreenSelection = preferences is null ? null : target;
                        window.LauncherEnabled = IsLauncherEnabled();
                        window.ApplyState();
                        window.RefreshWindows();
                    }
                }
                catch (Exception exception)
                {
                    System.Diagnostics.Debug.WriteLine($"Dock 打开失败：{exception}");
                    Close(target.Key);
                    _notify("冰蓝 Dock 未能打开，已恢复屏幕工作区。");
                }
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Dock 打开失败：{exception}");
            Close();
            _notify("冰蓝 Dock 未能打开，已恢复屏幕工作区。");
        }
    }

    public void Dispose()
    {
        try
        {
            Close();
        }
        finally
        {
            TeardownIsolation.RunStep(
                "ElevatedHelper",
                _elevatedHelper.Dispose,
                static (step, exception) => Services.StartupLog.WriteCrash($"DockHost.Dispose.{step}", exception));
        }
    }

    private void SyncElevatedHelperPolicy()
    {
        var enabled = _state.AllowElevatedWindowControl;
        if (!enabled)
        {
            _elevatedHelper.Stop();
            _elevatedHelper.ResetSessionDecline();
        }
        else if (!_lastAllowElevatedWindowControl)
        {
            _elevatedHelper.ResetSessionDecline();
        }
        _lastAllowElevatedWindowControl = enabled;
    }

    /// <summary>Pins the apps pinned to the Windows taskbar. Returns how many were added.</summary>
    internal int ImportTaskbarPins()
    {
        var added = 0;
        foreach (var app in DockShortcuts.ReadTaskbarPins())
        {
            if (DockPinRules.Pin(_state, app))
            {
                added++;
            }
        }
        if (added > 0)
        {
            RefreshSharedItems();
            _stateChanged();
        }
        return added;
    }

    private void Open(SurfaceMonitorSelection target, bool useScreenPreferences)
    {
        var window = new IceBlueDockWindow(_state, _style, _runtime)
        {
            ScreenSelection = useScreenPreferences ? target : null,
            GetOrCreateScreenPreferences = () => GetOrCreateScreenPreferences?.Invoke(target.Key),
            ReadFileBoxes = ReadFileBoxes,
            SendToFileBox = SendToFileBox,
            ResolvePanelForeground = ResolvePanelForeground,
            ResolveTopBarReservedBottomPx = ResolveTopBarReservedBottomPx,
            TryOpenTrayForApplication = TryOpenTrayForApplication,
            TryOpenTrayWithAttention = TryOpenTrayWithAttention,
            CanRevealHiddenTaskbar = CanRevealHiddenTaskbar,
            IsTemporaryTaskbarRevealActive = IsTemporaryTaskbarRevealActive,
            TryRevealHiddenTaskbarAsync = TryRevealHiddenTaskbarAsync,
            ElevatedHelper = _elevatedHelper,
            IsInteractiveQa = IsInteractiveQa,
            LauncherEnabled = IsLauncherEnabled(),
            ControlCenterServices = ControlCenterServices,
            PerformanceSampler = PerformanceSampler
        };
        if (LauncherRequested is not null)
        {
            window.LauncherRequested += LauncherRequested;
        }
        window.DockStateChanged += _stateChanged;
        window.IsVisibleChanged += (_, _) => DockPlacementChanged?.Invoke();
        window.PerformanceDemandChanged += () => SamplingDemandChanged?.Invoke();
        window.LocationChanged += (_, _) => DockPlacementChanged?.Invoke();
        window.SizeChanged += (_, _) => DockPlacementChanged?.Invoke();
        window.SharedItemsChanged += RefreshSharedItems;
        if (AppSettingsRequested is not null)
        {
            window.AppSettingsRequested += AppSettingsRequested;
        }
        window.SettingsRequested += _openSettings;
        window.CommandFailed += message =>
        {
            if (!window.LastCommandFailureShownInline)
            {
                _notify(message);
            }
        };
        window.ShellRecovered += () => ShellRecovered?.Invoke();
        window.ExplorerNotified += () => ExplorerNotified?.Invoke();
        window.ShowDesktopTriggered += () => ShowDesktopTriggered?.Invoke();
        window.HideRequested += () =>
        {
            if (window.ScreenSelection is not null)
            {
                if (GetOrCreateScreenPreferences?.Invoke(target.Key) is not { } preferences)
                {
                    return;
                }
                preferences.DockEnableMode = ScreenSurfaceEnableMode.Disabled;
            }
            else
            {
                _state.IsEnabled = false;
            }
            Apply();
            _stateChanged();
        };
        window.Closed += (_, _) =>
        {
            if (_windows.TryGetValue(target.Key, out var current) && ReferenceEquals(current, window))
            {
                _windows.Remove(target.Key);
                Applied?.Invoke();
            }
            DockPlacementChanged?.Invoke();
        };
        _windows.Add(target.Key, window);
        window.Show();
        if (_sessionLocked)
        {
            window.SetSessionLocked(true);
        }
    }

    private void RefreshSharedItems()
    {
        foreach (var window in _windows.Values.ToArray()) window.RefreshSharedItems();
    }

    private void Close(string key)
    {
        if (_windows.Remove(key, out var window)) window.Close();
    }

    private void Close()
    {
        var windows = _windows.Values.ToArray();
        _windows.Clear();
        foreach (var window in windows)
        {
            TeardownIsolation.RunStep(
                "Window",
                () =>
                {
                    if (!window.IsClosingOrClosed) window.Close();
                },
                static (step, exception) => Services.StartupLog.WriteCrash($"DockHost.Close.{step}", exception));
        }
    }
}

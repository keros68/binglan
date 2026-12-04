using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Services;

/// <summary>
/// Owns a lightweight Win32 message-only window that registers all machine-local global
/// hotkeys independently of whether the top bar or Dock is open.
/// </summary>
internal sealed class GlobalHotkeyHost : IDisposable
{
    private const int BaseHotkeyId = 0x5E41;
    private const int MaxRecoveryRetryCount = 3;
    private static readonly TimeSpan RecoveryRetryInterval = TimeSpan.FromMilliseconds(500);
    private static readonly nint HwndMessage = new(-3);

    private readonly HwndSource _source;
    private readonly DispatcherTimer _retryTimer;
    private readonly Dictionary<GlobalHotkeyKind, string> _registered = [];
    private GlobalHotkeysState? _lastState;
    private bool _lastLauncherEnabled;
    private bool _lastCleanDesktopEnabled;
    private bool _lastSuspendAll;
    private int _remainingRecoveryRetries;
    private bool _disposed;

    internal GlobalHotkeyHost()
    {
        var parameters = new HwndSourceParameters("BingLanGlobalHotkeys")
        {
            ParentWindow = HwndMessage,
            WindowStyle = 0,
            Width = 0,
            Height = 0
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        _retryTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = RecoveryRetryInterval
        };
        _retryTimer.Tick += OnRetryTimerTick;
    }

    internal event Action<GlobalHotkeyKind>? HotkeyPressed;

    internal nint Handle => _disposed ? 0 : _source.Handle;

    internal bool IsRegistered(GlobalHotkeyKind kind) => _registered.ContainsKey(kind);

    internal string? RegisteredText(GlobalHotkeyKind kind) =>
        _registered.TryGetValue(kind, out var text) ? text : null;

    internal void Sync(
        GlobalHotkeysState state,
        bool launcherEnabled,
        bool cleanDesktopEnabled,
        bool suspendAll = false)
    {
        if (_disposed || _source.Handle == 0)
        {
            return;
        }
        _lastState = state;
        _lastLauncherEnabled = launcherEnabled;
        _lastCleanDesktopEnabled = cleanDesktopEnabled;
        _lastSuspendAll = suspendAll;

        var anyFailed = false;
        foreach (var kind in GlobalHotkeyRules.AllKinds)
        {
            var enabled = (!suspendAll || GlobalHotkeyRules.IsExemptFromSuspension(kind)) && kind switch
            {
                GlobalHotkeyKind.Launcher or GlobalHotkeyKind.LauncherFiles or GlobalHotkeyKind.LauncherGroups => launcherEnabled,
                GlobalHotkeyKind.ToggleDesktopIcons => cleanDesktopEnabled,
                _ => true
            };
            var wanted = enabled ? GlobalHotkeyRules.Get(state, kind) : string.Empty;
            if (!SyncSingle(kind, wanted))
            {
                anyFailed = true;
            }
        }

        if (anyFailed)
        {
            _remainingRecoveryRetries = MaxRecoveryRetryCount;
            if (!_retryTimer.IsEnabled)
            {
                _retryTimer.Start();
            }
        }
        else
        {
            _remainingRecoveryRetries = 0;
            _retryTimer.Stop();
        }
    }

    /// <summary>
    /// Checks whether a candidate combination is free, distinguishing another BingLan slot
    /// from an external application. Temporarily lifts <paramref name="kind"/>'s own live
    /// registration so re-recording the same key succeeds.
    /// </summary>
    internal GlobalHotkeyProbeResult Probe(GlobalHotkeyKind kind, string candidateText)
    {
        if (_disposed || _source.Handle == 0 || TopBarSearchRules.ParseHotkey(candidateText) is not { } binding)
        {
            return GlobalHotkeyProbeResult.OwnedByOtherProgram;
        }

        if (GlobalHotkeyRules.FindRegisteredConflict(_registered, kind, candidateText) is { } registeredConflict)
        {
            return GlobalHotkeyProbeResult.OwnedByBingLan(registeredConflict);
        }
        if (_lastState is not null
            && GlobalHotkeyRules.FindInternalConflict(_lastState, kind, candidateText) is { } configuredConflict)
        {
            return GlobalHotkeyProbeResult.OwnedByBingLan(configuredConflict);
        }

        var id = HotkeyId(kind);
        var wasRegistered = _registered.TryGetValue(kind, out var previousText);
        if (wasRegistered)
        {
            UnregisterSingle(kind);
        }

        var free = TopBarNativeMethods.RegisterHotKey(
            _source.Handle,
            id,
            binding.Modifiers | TopBarNativeMethods.ModNoRepeat,
            binding.VirtualKey);
        if (free)
        {
            TopBarNativeMethods.UnregisterHotKey(_source.Handle, id);
        }

        if (_lastState is not null)
        {
            Sync(_lastState, _lastLauncherEnabled, _lastCleanDesktopEnabled, _lastSuspendAll);
        }
        else if ((!_lastSuspendAll || GlobalHotkeyRules.IsExemptFromSuspension(kind))
            && wasRegistered && !string.IsNullOrEmpty(previousText))
        {
            SyncSingle(kind, previousText);
        }

        return free
            ? GlobalHotkeyProbeResult.Available
            : GlobalHotkeyProbeResult.OwnedByOtherProgram;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _retryTimer.Stop();
        _retryTimer.Tick -= OnRetryTimerTick;
        foreach (var kind in _registered.Keys.ToArray())
        {
            UnregisterSingle(kind);
        }
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private void OnRetryTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _source.Handle == 0 || _lastState is null || _remainingRecoveryRetries <= 0)
        {
            _remainingRecoveryRetries = 0;
            _retryTimer.Stop();
            return;
        }

        _remainingRecoveryRetries--;
        var anyFailed = false;
        foreach (var kind in GlobalHotkeyRules.AllKinds)
        {
            var enabled = (!_lastSuspendAll || GlobalHotkeyRules.IsExemptFromSuspension(kind)) && kind switch
            {
                GlobalHotkeyKind.Launcher or GlobalHotkeyKind.LauncherFiles or GlobalHotkeyKind.LauncherGroups => _lastLauncherEnabled,
                GlobalHotkeyKind.ToggleDesktopIcons => _lastCleanDesktopEnabled,
                _ => true
            };
            var wanted = enabled ? GlobalHotkeyRules.Get(_lastState, kind) : string.Empty;
            if (!string.IsNullOrWhiteSpace(wanted) && !_registered.ContainsKey(kind) && !SyncSingle(kind, wanted))
            {
                anyFailed = true;
            }
        }

        if (!anyFailed || _remainingRecoveryRetries <= 0)
        {
            _remainingRecoveryRetries = 0;
            _retryTimer.Stop();
        }
    }

    private bool SyncSingle(GlobalHotkeyKind kind, string wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted))
        {
            UnregisterSingle(kind);
            return true;
        }
        if (_registered.TryGetValue(kind, out var existing)
            && string.Equals(existing, wanted, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        UnregisterSingle(kind);
        if (TopBarSearchRules.ParseHotkey(wanted) is not { } binding)
        {
            return true;
        }
        if (TopBarNativeMethods.RegisterHotKey(
                _source.Handle,
                HotkeyId(kind),
                binding.Modifiers | TopBarNativeMethods.ModNoRepeat,
                binding.VirtualKey))
        {
            _registered[kind] = TopBarSearchRules.FormatHotkey(binding);
            return true;
        }
        return false;
    }

    private void UnregisterSingle(GlobalHotkeyKind kind)
    {
        if (_registered.Remove(kind) && _source.Handle != 0)
        {
            TopBarNativeMethods.UnregisterHotKey(_source.Handle, HotkeyId(kind));
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == TopBarNativeMethods.WmHotkey)
        {
            var id = (int)wParam;
            var offset = id - BaseHotkeyId;
            if (offset >= 0 && offset < GlobalHotkeyRules.AllKinds.Count)
            {
                var kind = (GlobalHotkeyKind)offset;
                handled = true;
                // Ignore stale WM_HOTKEY messages that were already queued when the chord was unregistered.
                if (_registered.ContainsKey(kind))
                {
                    HotkeyPressed?.Invoke(kind);
                }
            }
        }
        return 0;
    }

    private static int HotkeyId(GlobalHotkeyKind kind) => BaseHotkeyId + (int)kind;
}

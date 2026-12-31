using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Taskbar;

namespace BingLan.App.Taskbar;

internal enum TaskbarFullHideFailureKind { StateChange, GuardExited, HideTimeout }
internal readonly record struct TaskbarFullHideFailure(string Reason, TaskbarFullHideFailureKind Kind);

internal sealed class TaskbarFullHideController : IDisposable
{
    private const int RevealGraceMs = 750;
    private const long FlagsSanityRecheckMs = 30_000;
    private const long FastPollBurstMs = 5_000;
    private static readonly TimeSpan FastPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SettledPollInterval = TimeSpan.FromMilliseconds(5000);
    private static readonly TimeSpan ShellWaitLimit = TimeSpan.FromMilliseconds(1500);
    private Task? _menuFocus;
    private const uint EventSystemMenuPopupStart = 0x0006;
    private const uint EventSystemMenuPopupEnd = 0x0007;
    private const uint EventObjectLocationChange = 0x800B;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer = new() { Interval = FastPollInterval };
    private readonly TaskbarFullHideWindows _windows = new();
    private readonly Func<TaskbarFullHideJournal, Task<bool>> _restore;
    private readonly List<BackgroundWinEventPump.WinEventSubscription> _hooks = [];
    private readonly List<BackgroundWinEventPump.WinEventSubscription> _barHooks = [];
    private HashSet<nint> _observedBars = [];
    private readonly HashSet<nint> _unmaskableBars = [];
    private Task? _maskChange;
    private Task? _settingsCheck;
    private Task? _shellUpdate;
    private TaskbarFullHideJournal? _verifiedFlags;
    private long _flagsGeneration;
    private long _lastFlagsVerifiedAt;
    private long _fastPollUntil;
    private nint _cachedClassifiedWindow;
    private string _cachedClassifiedClass = string.Empty;
    private TaskbarFullHideForeground _cachedClassifiedKind;
    private volatile bool _requestedInput;
    private TaskbarFullHideJournal? _journal;
    private Process? _guard;
    private bool _notifyWhenRestored;
    private Task<bool>? _stopTask;
    private Task<bool>? _restoreWorker;
    private CancellationTokenSource? _switchRevealCts;
    private (uint Pid, long Start) _explorer;
    private (uint Pid, long Start) _nativeTrayExplorer;
    private nint _nativeTrayOverflowWindow;
    private nint _foreground;
    private long _foregroundAt;
    private long _minimizedAt = -1000;
    private long _revealUntil;
    private long _quickLinkUntil;
    private long _startMenuUntil;
    private long _nativeTrayUntil;
    private long _hiddenInputUntil;
    private readonly TaskbarHideTimeout _hideTimeout = new();
    private bool? _lastSettledShow;
    private bool _initial, _panelSession, _quickLinkSession, _startMenuSession, _nativeTraySession, _hiddenInputSession, _readyToUse, _quickLinkInputReady, _startMenuInputReady, _nativeTrayInputReady, _hiddenInputReady, _disposed;
    private int _revealCount, _quickLinkCount, _startMenuCount, _nativeTrayCount, _hiddenInputCount, _queued;

    internal TaskbarFullHideController(Func<TaskbarFullHideJournal, Task<bool>>? restore = null)
    {
        _restore = restore ?? (journal => Task.Run(() => TaskbarFullHideRecovery.Restore(journal, attempts: 6)));
        _timer.Tick += (_, _) => Reconcile();
    }

    private void InvalidateVerifiedFlags()
    {
        Interlocked.Increment(ref _flagsGeneration);
        _verifiedFlags = null;
    }

    private void SetTimerInterval(TimeSpan desired)
    {
        if (_timer.Interval != desired)
        {
            _timer.Interval = desired;
        }
    }

    internal void NotifyEnvironmentOrDisplayChanged()
    {
        if (_disposed) return;
        _windows.ForceNextFullScan();
        InvalidateVerifiedFlags();
        _fastPollUntil = Environment.TickCount64 + FastPollBurstMs;
        SetTimerInterval(FastPollInterval);
        if (IsActive) Queue();
    }

    internal bool IsActive { get; private set; }
    internal bool NeedsRestore => _journal is not null;
    internal bool IsRestoring => _stopTask is { IsCompleted: false };
    internal bool IsTemporarySwitchRevealActive => _switchRevealCts is not null;
    internal event Action<TaskbarFullHideFailure>? Failed;
    internal event Action? Restored;
    internal event Action<bool>? EdgeBlockingChanged;
    internal event Action? SwitchRevealChanged;

    internal async Task<bool> StartAsync(Func<bool> mayStart)
    {
        if (_disposed || NeedsRestore) return false;
        TaskbarFullHideJournal? journal = null;
        var started = false;
        try
        {
            var desktop = _windows.Read();
            if (desktop.Primary == 0) return false;
            var original = await Task.Run(() => TaskbarFullHideWindows.TryReadFlags(desktop.Primary, desktop.Pid))
                .WaitAsync(ShellWaitLimit);
            if (original is < 0 or > 3 || _disposed || !mayStart() || NeedsRestore
                || !TaskbarFullHideWindows.IsSameBar(desktop.Primary, desktop.Pid)) return false;
            using var host = Process.GetCurrentProcess();
            journal = new TaskbarFullHideJournal(TaskbarFullHideJournal.CurrentSchemaVersion, Guid.NewGuid(),
                host.Id, host.StartTime.ToUniversalTime().Ticks, original,
                new TaskbarFullHideShell(desktop.Pid, desktop.Start, desktop.Bars.Select(window => (long)window).ToArray()));
            using var ready = TaskbarFullHideRecovery.CreateReadyEvent(journal.RunId);
            using var stop = TaskbarFullHideRecovery.CreateStopEvent(journal.RunId);
            if (!await Task.Run(() => TaskbarFullHideRecovery.Write(journal))) return false;
            _journal = journal;
            if (_disposed || !mayStart()) return false;

            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, TaskbarFullHideRecovery.GuardImageName))
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add(TaskbarFullHideRecovery.GuardSwitch);
            start.ArgumentList.Add(journal.RunId.ToString("N"));
            _guard = Process.Start(start);
            if (_guard is { } guard)
            {
                ObserveGuard(guard, journal.RunId);
            }
            var deadline = Environment.TickCount64 + 2000;
            while (_guard is { HasExited: false } && !ready.WaitOne(0) && Environment.TickCount64 < deadline && mayStart())
                await Task.Delay(25);
            if (_disposed || _journal != journal || !mayStart() || _guard is not { HasExited: false } || !ready.WaitOne(0))
                return false;

            _initial = true;
            _panelSession = false;
            _quickLinkSession = false;
            _startMenuSession = false;
            _nativeTraySession = false;
            _hiddenInputSession = false;
            _quickLinkInputReady = false;
            _startMenuInputReady = false;
            _nativeTrayInputReady = false;
            _hiddenInputReady = false;
            _quickLinkUntil = 0;
            _startMenuUntil = 0;
            _nativeTrayUntil = 0;
            _hiddenInputUntil = 0;
            _nativeTrayExplorer = default;
            _nativeTrayOverflowWindow = 0;
            _foreground = 0;
            Interlocked.Exchange(ref _minimizedAt, -1000);
            _hideTimeout.Reset();
            _explorer = default;
            _cachedClassifiedWindow = 0;
            _cachedClassifiedClass = string.Empty;
            InvalidateVerifiedFlags();
            _fastPollUntil = Environment.TickCount64 + FastPollBurstMs;
            SetTimerInterval(FastPollInterval);
            Subscribe(DockNativeMethods.EventSystemMinimizeStart, minimize: true);
            Subscribe(DockNativeMethods.EventSystemForeground, minimize: false);
            _timer.Start();
            IsActive = true;
            TaskbarEdgeGuard.FullHideOwnsTaskbars = true;
            TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
            Reconcile();
            started = IsActive;
            return started;
        }
        catch (Exception exception) when (exception is IOException or Win32Exception or InvalidOperationException
            or UnauthorizedAccessException or TimeoutException)
        {
            Debug.WriteLine(exception);
            return false;
        }
        finally
        {
            if (!started && journal is not null && _journal == journal) await StopAsync();
        }
    }

    internal Task<bool> StopAsync()
    {
        if (_stopTask is { IsCompleted: false }) return _stopTask;
        Suspend();
        if (_journal is not { } journal) return Task.FromResult(FinishStop(restored: true));
        return _stopTask = RestoreAsync(journal);
    }

    private async Task<bool> RestoreAsync(TaskbarFullHideJournal journal)
    {
        var restored = await RestoreWorker(journal);
        if (_disposed || _journal != journal) return !NeedsRestore;
        if (!FinishStop(restored))
        {
            _notifyWhenRestored = true;
            return false;
        }

        // A mode apply can finish a failed restore before the timer gets another turn.
        if (_notifyWhenRestored)
        {
            _notifyWhenRestored = false;
            Restored?.Invoke();
        }
        return true;
    }

    // Dispose may run before the UI continuation of StopAsync. Join the native work only,
    // never a continuation that needs this dispatcher to run.
    private Task<bool> RestoreWorker(TaskbarFullHideJournal journal) =>
        _restoreWorker is { } pending && (IsRestoring || !pending.IsCompleted) ? pending
            : _restoreWorker = _restore(journal);

    private void ObserveGuard(Process guard, Guid run)
    {
        var startedAt = Environment.TickCount64;
        guard.Exited += (_, _) =>
        {
            int? exitCode = null;
            try { exitCode = guard.ExitCode; }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            var elapsed = Math.Max(0, Environment.TickCount64 - startedAt);
            if (_dispatcher.HasShutdownStarted) return;
            _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                // Stop and a later start may complete before this callback reaches the dispatcher.
                if (_disposed || _journal?.RunId != run || !ReferenceEquals(_guard, guard)) return;
                RuntimeDiagnostics.Record("Taskbar.FullHide",
                    $"guard exit active={IsActive} stopping={IsRestoring} code={exitCode?.ToString() ?? "unknown"} elapsedMs={elapsed}");
                if (IsActive) Fail("恢复守护进程已退出。", TaskbarFullHideFailureKind.GuardExited);
            });
        };
        guard.EnableRaisingEvents = true;
    }

    private void Suspend()
    {
        IsActive = false;
        InvalidateVerifiedFlags();
        _cachedClassifiedWindow = 0;
        _cachedClassifiedClass = string.Empty;
        _maskChange = null;
        _settingsCheck = null;
        _shellUpdate = null;
        _readyToUse = false;
        _revealCount = 0;
        _revealUntil = 0;
        _quickLinkCount = 0;
        _quickLinkUntil = 0;
        _quickLinkSession = false;
        _quickLinkInputReady = false;
        _startMenuCount = 0;
        _startMenuUntil = 0;
        _startMenuSession = false;
        _startMenuInputReady = false;
        _nativeTrayCount = 0;
        _nativeTrayUntil = 0;
        _nativeTraySession = false;
        _nativeTrayInputReady = false;
        _nativeTrayExplorer = default;
        _nativeTrayOverflowWindow = 0;
        _hiddenInputCount = 0;
        _hiddenInputUntil = 0;
        _hiddenInputSession = false;
        _hiddenInputReady = false;
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        ClearBarHooks();
        _timer.Stop();
        EdgeBlockingChanged?.Invoke(NeedsRestore);
    }

    private bool FinishStop(bool restored)
    {
        if (!restored)
        {
            // The bar may still be hidden with input off, so keep the edge from revealing it.
            EdgeBlockingChanged?.Invoke(true);
            SetTimerInterval(FastPollInterval);
            if (!_disposed) _timer.Start();
            return false;
        }
        _journal = null;
        EdgeBlockingChanged?.Invoke(false);
        TaskbarEdgeGuard.FullHideOwnsTaskbars = false;
        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
        _guard?.Dispose();
        _guard = null;
        return true;
    }

    private void Subscribe(uint type, bool minimize) => _hooks.Add(BackgroundWinEventPump.Shared.Subscribe(type, type,
        static e => e.Window != 0 && e.ObjectId == 0 && e.ChildId == 0,
        e =>
        {
            if (minimize)
            {
                // WinEvent time shares GetTickCount's low 32 bits.
                var now = Environment.TickCount64;
                Interlocked.Exchange(ref _minimizedAt, now - unchecked((uint)now - e.EventTime));
            }
            Queue();
        }, flags: DockNativeMethods.WineventOutOfContext));

    private void Queue()
    {
        if (_dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _queued, 1) != 0) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            Interlocked.Exchange(ref _queued, 0);
            if (IsActive) Reconcile();
        });
    }

    private void Reconcile()
    {
        if (!IsActive)
        {
            if (NeedsRestore && !IsRestoring) _ = StopAsync();
            return;
        }

        using var measurement = UiDiagnostics.Measure("任务栏完全隐藏状态核对");
        _readyToUse = false;
        _quickLinkInputReady = false;
        _startMenuInputReady = false;
        _nativeTrayInputReady = false;
        _hiddenInputReady = false;
        try
        {
            if (_guard is null)
            {
                Fail("恢复守护进程不可用。");
                return;
            }
            TaskbarFullHideSnapshotResult desktop;
            using (UiDiagnostics.Measure("任务栏完全隐藏读取窗口"))
            {
                var read = _windows.Read();
                desktop = new TaskbarFullHideSnapshotResult(read.Primary, read.Pid, read.Start, read.Bars);
            }
            var (primary, pid, started, bars) = (desktop.Primary, desktop.Pid, desktop.Start, desktop.Bars);
            if (primary == 0)
            {
                _readyToUse = false;
                _quickLinkInputReady = false;
                _startMenuInputReady = false;
                _nativeTrayInputReady = false;
                _hiddenInputReady = false;
                SetTimerInterval(FastPollInterval);
                return; // Explorer is rebuilding; keep the journal and wait for its new primary.
            }

            Volatile.Write(ref _observedBars, bars.ToHashSet());
            // Every visibility mode must record newly discovered bars before touching them.
            // The recovery mutex can be held by a worker waiting on the old Explorer.
            if (_shellUpdate is { IsCompleted: false })
            {
                SetTimerInterval(FastPollInterval);
                return;
            }
            var handles = bars.Select(bar => (long)bar).ToArray();
            if (!_journal!.MatchesShell(pid, started, handles))
            {
                InvalidateVerifiedFlags();
                SetTimerInterval(FastPollInterval);
                _shellUpdate = UpdateShellAsync(_journal, new TaskbarFullHideShell(pid, started, handles));
                return;
            }
            if (_explorer != (pid, started))
            {
                _unmaskableBars.Clear();
                ClearBarHooks();
                SubscribeBars(TaskbarNativeMethods.EventObjectShow, TaskbarNativeMethods.EventObjectHide, pid);
                SubscribeBars(EventObjectLocationChange, EventObjectLocationChange, pid);
                _barHooks.Add(BackgroundWinEventPump.Shared.Subscribe(
                    EventSystemMenuPopupStart, EventSystemMenuPopupEnd,
                    static e => e.ObjectId == 0 && e.ChildId == 0,
                    _ => Queue(), processId: pid));
                _lastSettledShow = null;
                _explorer = (pid, started);
                InvalidateVerifiedFlags();
                _fastPollUntil = Environment.TickCount64 + FastPollBurstMs;
                if (_nativeTrayExplorer != (pid, started))
                {
                    _nativeTraySession = false;
                    _nativeTrayInputReady = false;
                    _nativeTrayUntil = 0;
                    _nativeTrayExplorer = default;
                    _nativeTrayOverflowWindow = 0;
                }
            }

            var now = Environment.TickCount64;
            if (_verifiedFlags == _journal && now - _lastFlagsVerifiedAt >= FlagsSanityRecheckMs)
            {
                InvalidateVerifiedFlags();
            }
            var kind = ObserveForeground(now, bars, pid);
            var revealing = _revealCount > 0 || now < _revealUntil;
            var quickLinkRequested = _quickLinkCount > 0 || now < _quickLinkUntil;
            var allowGenericXamlQuickLink = quickLinkRequested || _quickLinkSession;
            var quickLinkPopup = TaskbarFullHideWindows.FindActiveQuickLinkPopup(bars, pid, allowGenericXamlQuickLink);
            var hasQuickLinkPopup = quickLinkPopup != 0;
            var otherPanelForeground = kind == TaskbarFullHideForeground.Panel
                && !TaskbarFullHideWindows.IsQuickLinkMenuForeground(_foreground, bars, pid, allowGenericXamlQuickLink);
            var quickLinkContext = quickLinkRequested
                || (hasQuickLinkPopup && !_panelSession)
                || (_quickLinkSession && (hasQuickLinkPopup || kind == TaskbarFullHideForeground.Taskbar));
            if (TaskbarFullHideRules.ShouldKeepTaskbarHiddenForQuickLink(
                    quickLinkContext,
                    revealing,
                    otherPanelForeground))
            {
                if (quickLinkRequested || hasQuickLinkPopup)
                {
                    _initial = false;
                    _panelSession = false;
                    _quickLinkSession = true;
                    var settledQuickLink = ApplyQuickLinkHidden(primary, pid, bars);
                    _quickLinkInputReady = settledQuickLink;
                    _hiddenInputReady = settledQuickLink;
                    _readyToUse = false;
                    if (settledQuickLink && _lastSettledShow != false)
                    {
                        _lastSettledShow = false;
                        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
                    }
                    if (hasQuickLinkPopup && kind == TaskbarFullHideForeground.Taskbar)
                    {
                        RepairMenuFocusForPopup(quickLinkPopup);
                    }
                    SetTimerInterval(FastPollInterval);
                    TrackResult(settledQuickLink);
                    return;
                }

                // Quick-link menu just closed while focus lingered on the hidden taskbar:
                // hand focus back to the desktop immediately so the bar never pops up.
                _quickLinkSession = false;
                _quickLinkInputReady = false;
                if (kind == TaskbarFullHideForeground.Taskbar
                    && !ShellSurfaceNativeMethods.HasHeldModifier()
                    && TaskbarFullHideWindows.ReadForeground() == _foreground)
                {
                    DockNativeMethods.SetForegroundWindow(DockNativeMethods.GetShellWindow());
                    kind = ObserveForeground(now, bars, pid);
                }
            }
            else if (_quickLinkSession)
            {
                _quickLinkSession = false;
                _quickLinkInputReady = false;
            }

            var startMenuRequested = _startMenuCount > 0 || now < _startMenuUntil;
            var isStartMenuForeground = ShellSurfaceNativeMethods.IsStartMenuForeground();
            var otherNonStartPanel = kind == TaskbarFullHideForeground.Panel && !isStartMenuForeground;
            var startMenuContext = startMenuRequested
                || (_startMenuSession && (isStartMenuForeground || kind == TaskbarFullHideForeground.Taskbar));
            if (TaskbarFullHideRules.ShouldKeepTaskbarHiddenForStartMenu(
                    startMenuContext,
                    revealing,
                    otherNonStartPanel))
            {
                if (startMenuRequested || isStartMenuForeground)
                {
                    _initial = false;
                    _panelSession = false;
                    _startMenuSession = true;
                    var settledStart = ApplyQuickLinkHidden(primary, pid, bars);
                    _startMenuInputReady = settledStart;
                    _hiddenInputReady = settledStart;
                    _readyToUse = false;
                    if (settledStart && _lastSettledShow != false)
                    {
                        _lastSettledShow = false;
                        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
                    }
                    SetTimerInterval(FastPollInterval);
                    TrackResult(settledStart);
                    return;
                }

                // Start menu just closed while focus lingered on the hidden taskbar:
                // hand focus back to the desktop immediately so the bar never pops up.
                _startMenuSession = false;
                _startMenuInputReady = false;
                if (kind == TaskbarFullHideForeground.Taskbar
                    && !ShellSurfaceNativeMethods.HasHeldModifier()
                    && TaskbarFullHideWindows.ReadForeground() == _foreground)
                {
                    DockNativeMethods.SetForegroundWindow(DockNativeMethods.GetShellWindow());
                    kind = ObserveForeground(now, bars, pid);
                }
            }
            else if (_startMenuSession)
            {
                _startMenuSession = false;
                _startMenuInputReady = false;
            }

            var nativeTrayRequested = _nativeTrayCount > 0 || now < _nativeTrayUntil;
            var nativeTraySameExplorer = _nativeTrayExplorer == (pid, started);
            var nativeTrayOwnedOrRequested = nativeTrayRequested || (_nativeTraySession && nativeTraySameExplorer);
            var visibleOverflow = nativeTrayOwnedOrRequested
                ? TaskbarFullHideWindows.FindVisibleTrayOverflow(pid)
                : 0;
            if (visibleOverflow != 0) _nativeTrayOverflowWindow = visibleOverflow;
            var trackedOverflow = visibleOverflow != 0 ? visibleOverflow : _nativeTrayOverflowWindow;
            var isOverflowForeground = nativeTrayOwnedOrRequested
                && TaskbarFullHideWindows.IsTrayOverflowForeground(_foreground, pid);
            var isTrayMenuForeground = nativeTrayOwnedOrRequested
                && TaskbarFullHideWindows.IsTrayContextMenuForeground(_foreground, bars, pid, trackedOverflow);
            var hasActiveTrayMenu = nativeTrayOwnedOrRequested
                && TaskbarFullHideWindows.HasActiveTrayContextMenu(bars, pid, _foreground, trackedOverflow);
            var otherNonTrayPanel = kind == TaskbarFullHideForeground.Panel
                && !isOverflowForeground
                && !isTrayMenuForeground;
            var nativeTraySurfaceActive = visibleOverflow != 0 || isOverflowForeground || hasActiveTrayMenu;
            var nativeTrayContext = nativeTrayRequested
                || (_nativeTraySession && nativeTraySameExplorer
                    && (nativeTraySurfaceActive || kind == TaskbarFullHideForeground.Taskbar));
            if (TaskbarFullHideRules.ShouldKeepTaskbarHiddenForNativeTray(
                    nativeTrayContext,
                    revealing,
                    otherNonTrayPanel))
            {
                if (nativeTrayRequested || nativeTraySurfaceActive)
                {
                    _initial = false;
                    _panelSession = false;
                    _nativeTraySession = true;
                    _nativeTrayExplorer = (pid, started);
                    var settledNativeTray = ApplyQuickLinkHidden(primary, pid, bars);
                    _nativeTrayInputReady = settledNativeTray;
                    _hiddenInputReady = settledNativeTray;
                    _readyToUse = false;
                    if (settledNativeTray && _lastSettledShow != false)
                    {
                        _lastSettledShow = false;
                        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
                    }
                    SetTimerInterval(FastPollInterval);
                    TrackResult(settledNativeTray);
                    return;
                }

                // Native tray overflow (and any Explorer tray menu) just closed while focus lingered
                // on the hidden taskbar: hand focus back to the desktop immediately so the bar never pops up.
                _nativeTraySession = false;
                _nativeTrayInputReady = false;
                _nativeTrayExplorer = default;
                _nativeTrayOverflowWindow = 0;
                if (kind == TaskbarFullHideForeground.Taskbar
                    && !ShellSurfaceNativeMethods.HasHeldModifier()
                    && TaskbarFullHideWindows.ReadForeground() == _foreground)
                {
                    DockNativeMethods.SetForegroundWindow(DockNativeMethods.GetShellWindow());
                    kind = ObserveForeground(now, bars, pid);
                }
            }
            else if (_nativeTraySession)
            {
                _nativeTraySession = false;
                _nativeTrayInputReady = false;
                _nativeTrayExplorer = default;
                _nativeTrayOverflowWindow = 0;
            }

            var hiddenInputRequested = _hiddenInputCount > 0 || now < _hiddenInputUntil;
            var silentInputContext = hiddenInputRequested
                || (_hiddenInputSession && kind == TaskbarFullHideForeground.Taskbar);
            if (TaskbarFullHideRules.ShouldKeepTaskbarHiddenForSilentInput(
                    silentInputContext,
                    revealing,
                    _panelSession,
                    kind == TaskbarFullHideForeground.Panel))
            {
                if (hiddenInputRequested)
                {
                    _initial = false;
                    _hiddenInputSession = true;
                    var settledSilent = ApplyQuickLinkHidden(primary, pid, bars);
                    _hiddenInputReady = settledSilent;
                    _readyToUse = false;
                    if (settledSilent && _lastSettledShow != false)
                    {
                        _lastSettledShow = false;
                        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
                    }
                    SetTimerInterval(FastPollInterval);
                    TrackResult(settledSilent);
                    return;
                }

                _hiddenInputSession = false;
                _hiddenInputReady = false;
                if (kind == TaskbarFullHideForeground.Taskbar
                    && !ShellSurfaceNativeMethods.HasHeldModifier()
                    && TaskbarFullHideWindows.ReadForeground() == _foreground)
                {
                    DockNativeMethods.SetForegroundWindow(DockNativeMethods.GetShellWindow());
                    kind = ObserveForeground(now, bars, pid);
                }
            }
            else if (_hiddenInputSession)
            {
                _hiddenInputSession = false;
                _hiddenInputReady = false;
            }

            var taskbarMenuOpen = TaskbarFullHideWindows.HasActiveTaskbarMenu(bars, pid, _foreground, _panelSession || revealing);
            var decision = TaskbarFullHideRules.Decide(kind, _panelSession, revealing,
                now - _foregroundAt, kind == TaskbarFullHideForeground.Taskbar && TaskbarFullHideWindows.PointerOverBar(bars),
                taskbarMenuOpen);
            if (!decision.Show && kind == TaskbarFullHideForeground.Taskbar
                && TaskbarFullHideRules.ShouldReleaseFocus(_initial, decision.SessionEnded,
                    now - Interlocked.Read(ref _minimizedAt), decision.SessionEnded && ShellSurfaceNativeMethods.HasHeldModifier())
                && TaskbarFullHideWindows.ReadForeground() == _foreground)
            {
                DockNativeMethods.SetForegroundWindow(DockNativeMethods.GetShellWindow());
                kind = ObserveForeground(now, bars, pid);
                taskbarMenuOpen = TaskbarFullHideWindows.HasActiveTaskbarMenu(bars, pid, _foreground, decision.PanelSession || revealing);
                decision = TaskbarFullHideRules.Decide(kind, decision.PanelSession, revealing, now - _foregroundAt, false, taskbarMenuOpen);
            }
            _initial = false;
            _panelSession = decision.PanelSession;

            bool settled;
            TaskbarHidePhase phase;
            using (UiDiagnostics.Measure("任务栏完全隐藏应用状态"))
            {
                settled = Apply(primary, pid, bars, decision.Show, out phase);
            }
            _readyToUse = decision.Show && settled;
            if (settled && _lastSettledShow != decision.Show)
            {
                _lastSettledShow = decision.Show;
                if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
                {
                    RuntimeDiagnostics.RecordDetail("Taskbar.FullHide", $"show={decision.Show} foreground={kind} "
                        + $"panel={_panelSession} revealing={revealing} menu={taskbarMenuOpen}");
                }
                TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
            }
            if (decision.Show && settled && kind == TaskbarFullHideForeground.Taskbar) RepairMenuFocus(pid);
            var hasActiveLease = revealing
                || quickLinkRequested
                || startMenuRequested
                || nativeTrayRequested
                || hiddenInputRequested
                || _switchRevealCts is not null
                || now < _fastPollUntil
                || _settingsCheck is { IsCompleted: false }
                || _maskChange is { IsCompleted: false };
            var calmHidden = settled && !decision.Show && !_panelSession && !hasActiveLease && _verifiedFlags == _journal;
            SetTimerInterval(calmHidden ? SettledPollInterval : FastPollInterval);
            // Explorer can refuse input changes while a shell panel is up; showing is retried
            // and only a taskbar that cannot be hidden ends the mode.
            TrackResult(settled || decision.Show, phase);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or ArgumentException)
        {
            Debug.WriteLine(exception);
            SetTimerInterval(FastPollInterval);
            TrackResult(false);
        }
    }

    private async Task UpdateShellAsync(TaskbarFullHideJournal journal, TaskbarFullHideShell shell)
    {
        var updated = journal with { Shell = shell };
        var saved = await Task.Run(() => TaskbarFullHideRecovery.Update(updated));
        if (!IsActive || _journal != journal) return;
        if (!saved)
        {
            Fail("无法保存 Windows 任务栏恢复记录。");
            return;
        }
        _journal = updated;
        _lastSettledShow = null;
        _hideTimeout.Reset();
        InvalidateVerifiedFlags();
        _fastPollUntil = Environment.TickCount64 + FastPollBurstMs;
        SetTimerInterval(FastPollInterval);
        _settingsCheck = null;
        _maskChange = null;
        Queue();
    }

    private void RepairMenuFocus(uint pid)
    {
        var popup = TaskbarFullHideWindows.FindXamlMenuPopup(pid);
        if (popup != 0) RepairMenuFocusForPopup(popup);
    }

    private void RepairMenuFocusForPopup(nint popup)
    {
        if (_menuFocus is { IsCompleted: false } || popup == 0) return;
        _menuFocus = Task.Run(() => TaskbarMenuKeyboardFocus.Repair(popup));
    }

    private void ClearBarHooks()
    {
        foreach (var hook in _barHooks) hook.Dispose();
        _barHooks.Clear();
    }

    private readonly record struct TaskbarFullHideSnapshotResult(nint Primary, uint Pid, long Start, nint[] Bars);

    private void SubscribeBars(uint first, uint last, uint pid) =>
        _barHooks.Add(BackgroundWinEventPump.Shared.Subscribe(first, last,
            e => e.ObjectId == 0 && e.ChildId == 0 && e.Window != 0
                && (Volatile.Read(ref _observedBars).Contains(e.Window)
                    || (e.EventType == TaskbarNativeMethods.EventObjectShow
                        && Core.Dock.ShellSurfaceWindows.IsTaskbar(ShellSurfaceNativeMethods.ClassNameOf(e.Window)))),
            e =>
            {
                if (!Volatile.Read(ref _observedBars).Contains(e.Window))
                {
                    InvalidateVerifiedFlags();
                }
                Queue();
            }, processId: pid));

    private bool EnsureMask(uint pid, nint[] bars, bool show)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return true;
        if (_maskChange is { IsCompleted: false }) return false;
        foreach (var bar in bars)
        {
            if (show ? !TaskbarVisibilityMask.Owns(bar)
                : _unmaskableBars.Contains(bar) || TaskbarVisibilityMask.IsMasked(bar)) continue;
            _maskChange = ChangeMaskAsync(_journal!, pid, bars, show);
            return false;
        }
        return true;
    }

    private async Task ChangeMaskAsync(TaskbarFullHideJournal journal, uint pid, nint[] bars, bool show)
    {
        // SetWindowLongPtr can wait for Explorer. Serialize writes with the existing recovery
        // mutex, and keep using SW_HIDE on systems where the extra protection is unavailable.
        var skipped = new List<nint>();
        var changed = await Task.Run(() => TaskbarFullHideRecovery.WithCurrentShell(journal, () =>
            TaskbarFullHideRules.ApplyToAll(bars, bar =>
            {
                if (!show && (TaskbarVisibilityMask.IsMasked(bar) || TaskbarVisibilityMask.Apply(bar, pid)))
                    return true;
                if (!TaskbarVisibilityMask.Restore(bar, pid)) return false;
                if (!show) skipped.Add(bar);
                return true;
            })));
        if (!IsActive || _journal != journal) return;
        if (RuntimeDiagnostics.IsDetailedRecordingEnabled)
            RuntimeDiagnostics.RecordDetail("Taskbar.Mask", $"show={show} bars={bars.Length} skipped={skipped.Count} applied={changed}");
        // Keep successful fallbacks even if a different display still needs recovery.
        _unmaskableBars.UnionWith(skipped);
        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
        if (changed) Queue();
    }

    private bool ApplyQuickLinkHidden(nint primary, uint pid, nint[] bars)
    {
        var protectedBars = EnsureMask(pid, bars, show: false);
        var inputReady = EnsureSettings(primary, pid, bars, enableInput: true);
        EdgeBlockingChanged?.Invoke(true);
        var settled = TaskbarFullHideRules.ApplyToAll(bars,
            bar => TaskbarFullHideWindows.HideKeepingInput(bar, pid));
        return settled && protectedBars && inputReady && bars.All(DockNativeMethods.IsWindowEnabled);
    }

    private bool Apply(nint primary, uint pid, nint[] bars, bool show, out TaskbarHidePhase phase)
    {
        var maskReady = EnsureMask(pid, bars, show);
        var settingsReady = EnsureSettings(primary, pid, bars, enableInput: show);
        EdgeBlockingChanged?.Invoke(!show);
        var inputsReady = true;
        var settled = TaskbarFullHideRules.ApplyToAll(bars, bar =>
        {
            // Only the display still carrying our mask waits for the background restore.
            if (show && TaskbarVisibilityMask.Owns(bar)) return false;
            var inputEnabled = DockNativeMethods.IsWindowEnabled(bar);
            if (inputEnabled != show)
            {
                inputsReady = false;
                if (show) TaskbarFullHideWindows.ApplyVisibility(bar, pid, show: false);
                return false;
            }
            // A background flags probe is not a failed hide. Require live proof on
            // every display and never use the previous state to authorize a reveal.
            if (!settingsReady)
                return TaskbarFullHideRules.IsStillHidden(_lastSettledShow, show, inputEnabled,
                    NativeMethods.IsWindowVisible(bar)) && TaskbarFullHideWindows.IsSameBar(bar, pid);
            return TaskbarFullHideWindows.ApplyVisibility(bar, pid, show);
        });
        // Bars can progress independently. Give the last one time to confirm
        // ShowWindowAsync after the shared setup and all input changes finish.
        phase = TaskbarFullHideRules.HidePhase(maskReady, settingsReady, inputsReady);
        return settled && maskReady;
    }

    // SHAppBarMessage and EnableWindow can wait for Explorer even after WM_NULL succeeds.
    // Only the flags are reusable until the next tick. A partial input change needs
    // another attempt within the menu's 300 ms deadline, independently of the timer.
    private bool EnsureSettings(nint primary, uint pid, nint[] bars, bool enableInput)
    {
        _requestedInput = enableInput;
        var journal = _journal!;
        var flagsReady = _verifiedFlags == journal;
        if (_settingsCheck is { IsCompleted: false }
            || (flagsReady && bars.All(bar => DockNativeMethods.IsWindowEnabled(bar) == enableInput)))
            return flagsReady;

        _settingsCheck = CheckSettingsAsync(journal, primary, pid, bars, enableInput);
        return flagsReady;
    }

    private async Task CheckSettingsAsync(TaskbarFullHideJournal journal, nint primary, uint pid, nint[] bars, bool enableInput)
    {
        var generation = Volatile.Read(ref _flagsGeneration);
        var flags = journal.OriginalAppBarFlags | TaskbarNativeMethods.AbsAutoHide;
        var flagsReady = false;
        var ready = await Task.Run(() =>
        {
            using var measurement = UiDiagnostics.Measure("后台核对任务栏自动隐藏与输入");
            var current = TaskbarFullHideWindows.TryReadFlags(primary, pid);
            if (current < 0) return false;
            if (current == flags && bars.All(bar => DockNativeMethods.IsWindowEnabled(bar) == enableInput))
            {
                flagsReady = true;
                return true;
            }

            // Serialize writes with recovery. A slow read can outlive a reveal request.
            return TaskbarFullHideRecovery.WithCurrentShell(journal, () =>
            {
                if (_requestedInput != enableInput || !TaskbarFullHideWindows.SetFlags(primary, pid, flags)) return false;
                // Apply checks each HWND independently so one unresponsive display does
                // not prevent an already enabled taskbar on another display from showing.
                flagsReady = true;
                return TaskbarFullHideRules.ApplyToAll(bars, bar =>
                    _requestedInput == enableInput && TaskbarFullHideWindows.ApplyInput(bar, pid, enableInput));
            });
        });
        if (!IsActive || _journal != journal) return;
        if (Volatile.Read(ref _flagsGeneration) != generation)
        {
            Queue();
            return;
        }
        var newlyVerified = flagsReady && _verifiedFlags != journal;
        _verifiedFlags = flagsReady ? journal : null;
        if (flagsReady)
        {
            _lastFlagsVerifiedAt = Environment.TickCount64;
        }
        // Persistent failures retry on the next external event, menu poll or timer tick.
        if (ready || newlyVerified || _requestedInput != enableInput) Queue();
    }

    private static TaskbarFullHideForeground ClassifyForeground(nint window)
    {
        var name = ShellSurfaceNativeMethods.ClassNameOf(window);
        if (name.Length == 0 || ShellSurfaceNativeMethods.ProcessNameOf(window) is not { } process)
            return TaskbarFullHideForeground.Unknown;
        return TaskbarFullHideRules.Classify(name, ShellSurfaceNativeMethods.ReadSystemSurface(window, name, process));
    }

    private TaskbarFullHideForeground ObserveForeground(long now, nint[] bars, uint explorerPid)
    {
        var window = TaskbarFullHideWindows.ReadForeground();
        if (window != _foreground)
        {
            _foreground = window;
            _foregroundAt = now;
        }

        TaskbarFullHideForeground kind;
        var currentClass = window != 0 ? ShellSurfaceNativeMethods.ClassNameOf(window) : string.Empty;
        if (window != 0
            && window == _cachedClassifiedWindow
            && _cachedClassifiedKind != TaskbarFullHideForeground.Unknown
            && currentClass.Length > 0
            && currentClass == _cachedClassifiedClass)
        {
            kind = _cachedClassifiedKind;
        }
        else
        {
            kind = ClassifyForeground(window);
            _cachedClassifiedWindow = kind == TaskbarFullHideForeground.Unknown ? 0 : window;
            _cachedClassifiedClass = kind == TaskbarFullHideForeground.Unknown ? string.Empty : currentClass;
            _cachedClassifiedKind = kind;
        }

        return kind is TaskbarFullHideForeground.Ordinary or TaskbarFullHideForeground.Popup
            && TaskbarFullHideWindows.IsTaskbarMenuWindow(window, bars, explorerPid)
            ? TaskbarFullHideForeground.Panel
            : kind;
    }

    private void TrackResult(bool settled, TaskbarHidePhase phase = TaskbarHidePhase.Auxiliary)
    {
        if (settled)
        {
            _hideTimeout.Reset();
            return;
        }
        if (!_hideTimeout.HasExpired(Environment.TickCount64, phase)) return;
        RuntimeDiagnostics.Record("Taskbar.FullHide", $"timeout bars={_observedBars.Count} phase={phase} "
            + $"maskPending={_maskChange is { IsCompleted: false }} settingsPending={_settingsCheck is { IsCompleted: false }}");
        Fail("Windows 任务栏未能切换显示状态。", phase == TaskbarHidePhase.Auxiliary
            ? TaskbarFullHideFailureKind.StateChange : TaskbarFullHideFailureKind.HideTimeout);
    }

    private void Fail(string reason, TaskbarFullHideFailureKind kind = TaskbarFullHideFailureKind.StateChange)
    {
        RuntimeDiagnostics.Record("Taskbar.FullHide", $"failed reason={reason}");
        // A fast restore can complete synchronously. Block reapplication before publishing Restored.
        _notifyWhenRestored = true;
        try { Failed?.Invoke(new TaskbarFullHideFailure(reason, kind)); }
        finally { _ = StopAsync(); }
    }

    /// <summary>
    /// Enables taskbar input for Win+X without revealing the taskbar window itself so
    /// right-clicking Start never flashes or pops the native taskbar onto the screen.
    /// </summary>
    internal async Task<Reveal?> PrepareQuickLinkMenuAsync()
    {
        if (!IsActive) return NeedsRestore ? new(null, ready: false) : null;
        var run = _journal!.RunId;
        _quickLinkCount++;
        try
        {
            var deadline = Environment.TickCount64 + 300;
            do
            {
                Reconcile();
                // If an explicit reveal already made the taskbar interactive, accept it instead
                // of timing out while waiting for the hidden-bar quick-link branch.
                if (_quickLinkInputReady || _readyToUse) return new(() => EndQuickLinkMenu(run), ready: true);
                if (!IsActive || _journal?.RunId != run) break;
                await Task.Delay(35);
            }
            while (Environment.TickCount64 < deadline);
        }
        catch
        {
            EndQuickLinkMenu(run);
            throw;
        }
        EndQuickLinkMenu(run);
        return new(null, ready: false);
    }

    private void EndQuickLinkMenu(Guid run)
    {
        if (!IsActive || _journal?.RunId != run) return;
        _quickLinkCount = Math.Max(0, _quickLinkCount - 1);
        _quickLinkUntil = Environment.TickCount64 + RevealGraceMs;
        Queue();
    }

    /// <summary>
    /// Enables taskbar input for opening the Windows Start menu from the Dock without
    /// revealing the fully hidden native taskbar strip.
    /// </summary>
    internal async Task<Reveal?> PrepareStartMenuAsync()
    {
        if (!IsActive) return NeedsRestore ? new(null, ready: false) : null;
        var run = _journal!.RunId;
        _startMenuCount++;
        try
        {
            var deadline = Environment.TickCount64 + 300;
            do
            {
                Reconcile();
                if (_startMenuInputReady || _quickLinkInputReady || _readyToUse)
                    return new(() => EndStartMenu(run), ready: true);
                if (!IsActive || _journal?.RunId != run) break;
                await Task.Delay(35);
            }
            while (Environment.TickCount64 < deadline);
        }
        catch
        {
            EndStartMenu(run);
            throw;
        }
        EndStartMenu(run);
        return new(null, ready: false);
    }

    private void EndStartMenu(Guid run)
    {
        if (!IsActive || _journal?.RunId != run) return;
        _startMenuCount = Math.Max(0, _startMenuCount - 1);
        _startMenuUntil = Environment.TickCount64 + RevealGraceMs;
        Queue();
    }

    /// <summary>
    /// Enables taskbar input for opening or closing the Windows 11 native tray overflow
    /// anchored to the BingLan top bar without flashing the fully hidden native taskbar.
    /// </summary>
    internal async Task<Reveal?> PrepareNativeTrayOverflowAsync()
    {
        if (!IsActive) return NeedsRestore ? new(null, ready: false) : null;
        var run = _journal!.RunId;
        _nativeTrayCount++;
        try
        {
            // Opening the tray panel from boot can need several reconcile passes before the
            // taskbar accepts input; wait longer than the lightweight Start/Win+X paths.
            var deadline = Environment.TickCount64 + 800;
            do
            {
                Reconcile();
                if (_nativeTrayInputReady || _quickLinkInputReady || _startMenuInputReady || _hiddenInputReady || _readyToUse)
                    return new(() => EndNativeTrayOverflow(run), ready: true);
                if (!IsActive || _journal?.RunId != run) break;
                await Task.Delay(35);
            }
            while (Environment.TickCount64 < deadline);
        }
        catch
        {
            EndNativeTrayOverflow(run);
            throw;
        }
        EndNativeTrayOverflow(run);
        return new(null, ready: false);
    }

    private void EndNativeTrayOverflow(Guid run)
    {
        if (!IsActive || _journal?.RunId != run) return;
        _nativeTrayCount = Math.Max(0, _nativeTrayCount - 1);
        _nativeTrayUntil = Environment.TickCount64 + RevealGraceMs;
        Queue();
    }

    /// <summary>
    /// Temporarily enables taskbar input without showing the fully hidden taskbar window so
    /// tray-icon UIA invocations (such as waking QQ/WeChat from Dock or the BingLan tray panel)
    /// do not pop the native Windows taskbar into view.
    /// </summary>
    internal async Task<Reveal?> PrepareHiddenInputAsync()
    {
        if (!IsActive) return NeedsRestore ? new(null, ready: false) : null;
        var run = _journal!.RunId;
        _hiddenInputCount++;
        try
        {
            var deadline = Environment.TickCount64 + 300;
            do
            {
                Reconcile();
                if (_hiddenInputReady || _nativeTrayInputReady || _startMenuInputReady || _quickLinkInputReady || _readyToUse)
                    return new(() => EndHiddenInput(run), ready: true);
                if (!IsActive || _journal?.RunId != run) break;
                await Task.Delay(35);
            }
            while (Environment.TickCount64 < deadline);
        }
        catch
        {
            EndHiddenInput(run);
            throw;
        }
        EndHiddenInput(run);
        return new(null, ready: false);
    }

    private void EndHiddenInput(Guid run)
    {
        if (!IsActive || _journal?.RunId != run) return;
        _hiddenInputCount = Math.Max(0, _hiddenInputCount - 1);
        _hiddenInputUntil = Environment.TickCount64 + 200;
        Queue();
    }

    internal async Task<Reveal?> RevealAsync()
    {
        if (!IsActive) return NeedsRestore ? new(null, ready: false) : null;
        var run = _journal!.RunId;
        _revealCount++;
        try
        {
            var deadline = Environment.TickCount64 + 350;
            do
            {
                Reconcile();
                if (_readyToUse) return new(() => EndReveal(run), ready: true);
                if (!IsActive || _journal?.RunId != run) break;
                await Task.Delay(50);
            }
            while (Environment.TickCount64 < deadline);
        }
        catch
        {
            EndReveal(run);
            throw;
        }
        EndReveal(run);
        return new(null, ready: false);
    }

    internal async Task<bool> RevealTemporarilyForSwitchAsync(nint monitorHandle = 0, int maxHoldMs = 7500)
    {
        if (!IsActive || _disposed)
        {
            return false;
        }

        var reveal = await RevealAsync();
        if (reveal is not { Ready: true })
        {
            reveal?.Dispose();
            return false;
        }

        var targetBar = ResolveTargetBar(monitorHandle);
        if (targetBar == 0)
        {
            reveal.Dispose();
            return false;
        }

        // Full-hide keeps ABS_AUTOHIDE enabled, so making the window visible alone can leave
        // it collapsed at the edge; bringing the taskbar forward expands its clickable strip.
        DockNativeMethods.SetForegroundWindow(targetBar);
        var expanded = await WaitForExpandedTaskbarAsync(targetBar, timeoutMs: 400);
        if (!expanded)
        {
            reveal.Dispose();
            return false;
        }

        _switchRevealCts?.Cancel();
        _switchRevealCts?.Dispose();
        var cts = new CancellationTokenSource();
        _switchRevealCts = cts;
        SwitchRevealChanged?.Invoke();
        var initialForeground = TaskbarFullHideWindows.ReadForeground();
        _ = HoldSwitchRevealAsync(reveal, initialForeground, maxHoldMs, cts);
        return true;
    }

    private nint ResolveTargetBar(nint monitorHandle)
    {
        var desktop = _windows.Read();
        if (monitorHandle != 0)
        {
            foreach (var bar in desktop.Bars)
            {
                if (DockNativeMethods.MonitorFromWindow(bar, DockNativeMethods.MonitorDefaultToNearest) == monitorHandle)
                {
                    return bar;
                }
            }
        }
        return desktop.Primary != 0 ? desktop.Primary : desktop.Bars.FirstOrDefault();
    }

    private static async Task<bool> WaitForExpandedTaskbarAsync(nint bar, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (NativeMethods.IsWindowVisible(bar)
                && DockNativeMethods.GetWindowRect(bar, out var rect)
                && rect.Right - rect.Left > 12
                && rect.Bottom - rect.Top > 12)
            {
                return true;
            }
            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }
            await Task.Delay(40);
        }
    }

    private async Task HoldSwitchRevealAsync(
        Reveal reveal,
        nint initialForeground,
        int maxHoldMs,
        CancellationTokenSource cts)
    {
        try
        {
            var token = cts.Token;
            var deadline = Environment.TickCount64 + maxHoldMs;
            var pointerGraceDeadline = deadline + 2500;
            while (!token.IsCancellationRequested && !_disposed && IsActive)
            {
                await Task.Delay(150, token);
                var currentForeground = TaskbarFullHideWindows.ReadForeground();
                if (currentForeground != 0 && currentForeground != initialForeground)
                {
                    var kind = ClassifyForeground(currentForeground);
                    if (kind == TaskbarFullHideForeground.Ordinary)
                    {
                        break;
                    }
                }

                var now = Environment.TickCount64;
                if (now >= deadline)
                {
                    var bars = Volatile.Read(ref _observedBars).ToArray();
                    if (now >= pointerGraceDeadline || bars.Length == 0 || !TaskbarFullHideWindows.PointerOverBar(bars))
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer reveal request or shutdown.
        }
        finally
        {
            reveal.Dispose();
            var cleared = false;
            if (ReferenceEquals(_switchRevealCts, cts))
            {
                _switchRevealCts = null;
                cleared = true;
            }
            cts.Dispose();
            if (cleared && !_disposed)
            {
                SwitchRevealChanged?.Invoke();
            }
        }
    }

    private void EndReveal(Guid run)
    {
        if (!IsActive || _journal?.RunId != run) return;
        _revealCount = Math.Max(0, _revealCount - 1);
        _revealUntil = Environment.TickCount64 + RevealGraceMs;
        SetTimerInterval(FastPollInterval);
        Queue();
    }

    internal sealed class Reveal(Action? release, bool ready) : IDisposable
    {
        private Action? _release = release;
        internal bool Ready { get; } = ready;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _switchRevealCts?.Cancel();
        _switchRevealCts?.Dispose();
        _switchRevealCts = null;
        Suspend();
        // The guard watches the host process and retries from the journal if Explorer
        // is still unavailable at exit. Never signal restoration on timeout.
        var restore = _journal is { } journal ? RestoreWorker(journal) : null;
        var restored = restore is null;
        try
        {
            if (restore is not null) restored = restore.Wait(ShellWaitLimit) && restore.Result;
        }
        catch (AggregateException exception)
        {
            Debug.WriteLine(exception);
        }
        if (!restored) RuntimeDiagnostics.Record("Taskbar.FullHide", "exit restore pending");
        FinishStop(restored);
        _guard?.Dispose();
        _guard = null;
    }
}

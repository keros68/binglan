using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Taskbar;
using Microsoft.Win32;

namespace BingLan.App.Taskbar;

/// <summary>
/// Isolated adapter for the native Explorer taskbar. It records what it changes in a
/// checkpoint before changing it, restores the system default on exit, after a crash
/// (next start) and on request. On Windows 11, transparent mode leases only Explorer's XAML
/// background; on Windows 10 transparent and blur are window accents on the Win32 taskbar.
/// Transparent and blur turn the user-level transparency effects on when they are off —
/// recorded in the same checkpoint and put back on restore — instead of asking the user
/// to flip the system setting. It only changes the taskbar while no other taskbar tool
/// runs, so the state it found is the system default, which is what a restore puts back.
/// </summary>
internal sealed class TaskbarAdapter : IDisposable
{
    private const int WsPopup = unchecked((int)0x80000000);
    private static readonly TimeSpan ReapplyDelay = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MinimumEventReapplyInterval = TimeSpan.FromMilliseconds(150);
    private const int CompetitorCheckTicks = 10;
    private const int AutoHideRecoveryAttemptCount = 5;
    private const uint TaskbarProbeTimeoutMilliseconds = 150;
    private const uint SmtoErrorOnExit = 0x0020;
    private static readonly string[] CompetingCustomizers =
        ["TranslucentTB", "TaskbarX", "RoundedTB", "StartAllBack"];
    private static readonly string[] TaskbarClasses =
        ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    private readonly string _checkpointPath;
    private readonly TaskbarXamlGuardStore _xamlGuardStore;
    private readonly HashSet<(uint Pid, long StartUtcTicks)> _attemptedExplorers = [];
    private readonly TaskbarFailureBreaker _breaker = new();
    private readonly DispatcherTimer _reapplyTimer;
    private readonly DispatcherTimer _keepAliveTimer;
    private readonly Services.BackgroundWinEventPump _pump;
    private readonly TaskbarPlatformOps _ops;
    private readonly List<Services.BackgroundWinEventPump.WinEventSubscription> _winEventSubscriptions = [];
    private List<nint> _taskbars = [];
    private readonly uint _taskbarCreatedMessage;
    private bool _shellNotificationQueued;
    private bool _taskbarCreatedPending;
    private bool _settingChangePending;
    private HwndSource? _messageWindow;
    private DateTime _lastEventReapply;
    private int _winEventQueued;
    private int _keepAliveTicks;
    private volatile bool _disposed;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly object _systemWriteLock = new();
    private CancellationTokenSource? _applyCancellation;
    private CancellationTokenSource? _reconcileCancellation;
    private volatile Task? _inFlightCompetitorRollback;
    private volatile Task? _inFlightReconcileAutoHide;
    private volatile Task? _inFlightXamlFallback;
    private volatile TaskbarXamlSession? _xamlSession;
    private volatile TaskbarXamlPendingAttempt? _pendingXamlAttempt;
    private TaskbarXamlPendingAttempt? _confirmingXamlAttempt;
    private (uint Pid, long StartUtcTicks)? _pidExhaustedExplorer;
    private int _requestVersion;
    private uint _explorerProcessId;
    private long _explorerStartUtcTicks;
    private bool _startupGuardReconciled;
    private volatile bool _isXamlTransparentTripped;
    private volatile int _heldAccent;
    private (nint Window, uint ProcessId) _autoHideTaskbar;
    private bool _ownsAutoHide;
    private int _autoHideRecoveryAttempts;

    private static readonly object XamlDllHashLock = new();
    private static (string Path, long Length, long LastWriteTicks, string Hash)? CachedXamlDllHash;

    internal TaskbarAdapter(
        string checkpointPath,
        Services.BackgroundWinEventPump? pump = null,
        TaskbarPlatformOps? ops = null)
    {
        _checkpointPath = checkpointPath;
        _xamlGuardStore = new TaskbarXamlGuardStore(
            TaskbarXamlGuardStore.PathForDataDirectory(Path.GetDirectoryName(checkpointPath)!));
        _pump = pump ?? Services.BackgroundWinEventPump.Shared;
        _ops = ops ?? TaskbarPlatformOps.Live;
        _taskbarCreatedMessage = TaskbarNativeMethods.RegisterWindowMessageW("TaskbarCreated");
        _reapplyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ReapplyDelay };
        _reapplyTimer.Tick += (_, _) =>
        {
            _reapplyTimer.Stop();
            Guard(Reapply);
        };
        _keepAliveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = KeepAliveInterval };
        _keepAliveTimer.Tick += (_, _) => Guard(KeepAlive);
    }

    /// <summary>The mode currently held on the taskbar.</summary>
    internal TaskbarMode ActiveMode { get; private set; } = TaskbarMode.SystemDefault;

    /// <summary>Why the requested mode is not active, or empty.</summary>
    internal string Problem { get; private set; } = string.Empty;

    /// <summary>Whether the persistent XAML circuit breaker is currently tripped for this machine fingerprint.</summary>
    internal bool IsXamlTransparentTripped => _isXamlTransparentTripped;

    /// <summary>Clears the tripped state for the current machine fingerprint so the user can retry transparent mode.</summary>
    internal bool ResetXamlBreakerForCurrentKey()
    {
        var environment = _ops.ReadEnvironment(false);
        var fingerprintKey = _ops.ReadXamlFingerprint(environment).ToKey();
        lock (_systemWriteLock)
        {
            var cleared = _xamlGuardStore.ResetTrippedForKey(fingerprintKey);
            _isXamlTransparentTripped = false;
            return cleared;
        }
    }

    internal event Action? StatusChanged;

    /// <summary>Explorer restarted and broadcast <c>TaskbarCreated</c>.</summary>
    internal event Action? ExplorerRestarted;

    /// <summary>The user turned auto-hide off in Windows while this app held it.</summary>
    internal event Action? AutoHideTakenOver;

    private static readonly Lazy<int?> WindowsUpdateRevision = new(() =>
    {
        try
        {
            return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", null) as int?;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    });

    // Looking for other taskbar tools lists processes, so the keep-alive tick leaves it to
    // its less frequent competitor check.
    internal static TaskbarEnvironment ReadEnvironment(bool lookForCompetitors = true) => new(
        Environment.OSVersion.Version.Build,
        SystemParameters.HighContrast,
        TaskbarNativeMethods.GetSystemMetrics(TaskbarNativeMethods.SmRemoteSession) != 0,
        IsSystemTransparencyEnabled(),
        lookForCompetitors ? CompetingCustomizers.FirstOrDefault(IsRunning) : null,
        WindowsUpdateRevision.Value);

    internal static long? ReadExplorerStartUtcTicks(uint processId) =>
        processId == 0 ? null : TaskbarFullHideWindows.ReadExplorerStart(processId);

    internal static TaskbarXamlFingerprint ReadXamlFingerprint(TaskbarEnvironment environment)
    {
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var explorerVersion = ReadFileVersion(Path.Combine(windowsDir, "explorer.exe"), "unknown");
        var system32 = Path.Combine(windowsDir, "System32");
        var taskbarViewPath = Path.Combine(system32, "Taskbar.View.dll");
        var taskbarDllPath = Path.Combine(system32, "Taskbar.dll");
        var taskbarModuleVersion = File.Exists(taskbarViewPath)
            ? ReadFileVersion(taskbarViewPath, "none")
            : File.Exists(taskbarDllPath)
                ? ReadFileVersion(taskbarDllPath, "none")
                : "none";
        var dllSha256 = ReadXamlDllSha256();
        return new TaskbarXamlFingerprint(
            environment.WindowsBuild,
            environment.WindowsUpdateRevision,
            explorerVersion,
            taskbarModuleVersion,
            dllSha256);
    }

    private static string ReadFileVersion(string path, string fallback)
    {
        try
        {
            if (!File.Exists(path)) return fallback;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0 || info.FilePrivatePart > 0)
            {
                return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
            }
            return string.IsNullOrWhiteSpace(info.FileVersion) ? fallback : info.FileVersion.Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return fallback;
        }
    }

    internal static string ReadXamlDllSha256()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "BingLan.Taskbar.Xaml.dll");
            var info = new FileInfo(path);
            if (!info.Exists) return "missing";
            var length = info.Length;
            var writeTicks = info.LastWriteTimeUtc.Ticks;
            lock (XamlDllHashLock)
            {
                if (CachedXamlDllHash is { } cached
                    && string.Equals(cached.Path, path, StringComparison.OrdinalIgnoreCase)
                    && cached.Length == length
                    && cached.LastWriteTicks == writeTicks)
                {
                    return cached.Hash;
                }
            }

            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            lock (XamlDllHashLock)
            {
                CachedXamlDllHash = (path, length, writeTicks, hash);
            }
            return hash;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    private static bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var process in processes)
        {
            process.Dispose();
        }
        return processes.Length > 0;
    }

    /// <summary>Undoes changes left by a previous run that did not exit cleanly.</summary>
    internal static bool RecoverFromCheckpoint(string checkpointPath) =>
        RecoverFromCheckpoint(checkpointPath, TaskbarPlatformOps.Live);

    internal static bool RecoverFromCheckpoint(string checkpointPath, TaskbarPlatformOps ops)
        => RecoverFromCheckpoint(checkpointPath, ops, null);

    private static bool RecoverFromCheckpoint(
        string checkpointPath, TaskbarPlatformOps ops, TaskbarXamlSession? liveSession)
    {
        if (!File.Exists(checkpointPath))
        {
            return liveSession is null || liveSession.Restore() == TaskbarXamlRestoreResult.Restored;
        }

        TaskbarCheckpoint? checkpoint;
        try
        {
            checkpoint = TaskbarCheckpoint.Parse(File.ReadAllText(checkpointPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (checkpoint is null)
        {
            if (liveSession is not null && liveSession.Restore() != TaskbarXamlRestoreResult.Restored) return false;
            // Unreadable or from a newer version: undo the one change that is always
            // safe to undo and keep the file aside instead of pretending success.
            // The file is only set aside once that undo worked, so a failed attempt is
            // retried on the next start.
            if (ops.TrySetAccent(ops.FindTaskbars(), TaskbarNativeMethods.AccentDisabled, out _))
            {
                TryMove(checkpointPath, checkpointPath + ".invalid");
            }
            return false;
        }

        var restored = Restore(checkpointPath, checkpoint, ops, liveSession);
        if (restored)
        {
            TryDelete(checkpointPath);
        }
        return restored;
    }

    /// <summary>
    /// Applies a mode; requests run one at a time and a newer one cancels an older one.
    /// Failures end at the system default taskbar and are reported through Problem, so
    /// the returned task never faults.
    /// </summary>
    internal Task ApplyAsync(TaskbarMode mode) => ApplyAsync(mode, forceReapply: false);

    private async Task ApplyAsync(TaskbarMode mode, bool forceReapply)
    {
        if (_disposed) return;
        if (!forceReapply && IsModeAlreadyCleanlyActive(mode))
        {
            return;
        }
        var version = Interlocked.Increment(ref _requestVersion);
        _applyCancellation?.Cancel();
        _reconcileCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _applyCancellation = cancellation;
        _xamlSession?.RequestStop();
        var entered = false;
        try
        {
            await _applyGate.WaitAsync(cancellation.Token);
            entered = true;
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            await ApplyCoreAsync(mode, version, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            // The next serialized request restores the previous lease before applying.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Any failure inside the adapter ends at the system default taskbar.
            Debug.WriteLine($"任务栏适配失败：{exception}");
            bool restored;
            try
            {
                restored = await RestoreActiveAsync();
            }
            catch (Exception restoreException) when (restoreException is not OutOfMemoryException)
            {
                Debug.WriteLine($"任务栏恢复失败：{restoreException}");
                restored = false;
            }
            if (!_disposed && version == Volatile.Read(ref _requestVersion))
                SetStatus(TaskbarMode.SystemDefault, restored
                    ? $"任务栏适配未能启用，已恢复进入前的状态：{exception.Message}"
                    : "任务栏适配出错，未能确认恢复，下次启动时会再次恢复");
        }
        finally
        {
            if (entered) _applyGate.Release();
            if (ReferenceEquals(_applyCancellation, cancellation)) _applyCancellation = null;
            cancellation.Dispose();
        }
    }

    private bool IsModeAlreadyCleanlyActive(TaskbarMode mode)
    {
        if (ActiveMode != mode || Problem.Length != 0 || _applyCancellation is not null)
        {
            return false;
        }
        if (mode != TaskbarMode.Transparent)
        {
            return false;
        }

        var current = _ops.ReadTaskbarIdentity();
        if (current.ProcessId == 0)
        {
            return false;
        }

        var environment = _ops.ReadEnvironment(false);
        if (TaskbarCompatibility.UsesWin32Taskbar(environment.WindowsBuild))
        {
            return HoldsAccent;
        }

        return _xamlSession?.IsActive == true
            && _explorerProcessId != 0
            && current.ProcessId == _explorerProcessId
            && (_explorerStartUtcTicks == 0
                || _ops.ReadExplorerStartUtcTicks(current.ProcessId) == _explorerStartUtcTicks);
    }

    private async Task ApplyCoreAsync(TaskbarMode mode, int version, CancellationToken cancellationToken)
    {
        _breaker.Reset();
        if (!await RestoreActiveAsync())
        {
            SetStatus(TaskbarMode.SystemDefault, "未能恢复任务栏原来的状态，暂不应用新的设置");
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
        SetStatus(TaskbarMode.SystemDefault, string.Empty);

        var environment = _ops.ReadEnvironment(true);
        if (!_startupGuardReconciled)
        {
            await Task.Run(() =>
            {
                lock (_systemWriteLock)
                {
                    EnsureStartupGuardReconciledLocked(environment);
                }
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
        }

        var compatibility = TaskbarCompatibility.Assess(mode, environment);
        if (!compatibility.IsSupported)
        {
            SetStatus(TaskbarMode.SystemDefault, compatibility.Reason);
            return;
        }

        var effectiveMode = compatibility.SubstituteMode ?? mode;
        switch (effectiveMode)
        {
            case TaskbarMode.Transparent when TaskbarCompatibility.UsesWin32Taskbar(environment.WindowsBuild):
                // Windows 10: the taskbar is a Win32 window, so transparency is a window
                // accent held and restored the same way as blur. It needs no system setting.
                await ApplyAccentAsync(
                    TaskbarMode.Transparent,
                    TaskbarNativeMethods.AccentEnableTransparentGradient,
                    turnOnSystemTransparency: false,
                    notice: string.Empty,
                    version,
                    cancellationToken);
                break;
            case TaskbarMode.Transparent:
                await ApplyXamlTransparentAsync(environment, version, cancellationToken);
                break;
            case TaskbarMode.Blur:
                await ApplyAccentAsync(
                    TaskbarMode.Blur,
                    TaskbarNativeMethods.AccentEnableBlurBehind,
                    turnOnSystemTransparency: true,
                    notice: compatibility.SubstituteMode is null ? string.Empty : compatibility.Reason,
                    version,
                    cancellationToken);
                break;
            case TaskbarMode.SmartHide:
                await ApplyAutoHideAsync(version, cancellationToken);
                break;
            default:
                SetStatus(TaskbarMode.SystemDefault, string.Empty);
                break;
        }
    }

    private async Task ApplyXamlTransparentAsync(
        TaskbarEnvironment environment,
        int version,
        CancellationToken cancellationToken)
    {
        var explorer = _ops.ReadTaskbarIdentity().ProcessId;
        if (explorer == 0)
        {
            SetStatus(TaskbarMode.SystemDefault, "尚未找到 Windows 任务栏，保持系统默认");
            return;
        }

        var gateCheck = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (
                        Superseded: true,
                        FallbackNotice: (string?)null,
                        FingerprintKey: string.Empty,
                        ExplorerStartUtcTicks: 0L,
                        PidExhaustedFallback: false);
                }

                var explorerStart = _ops.ReadExplorerStartUtcTicks(explorer) ?? 0L;
                var fingerprintKey = _ops.ReadXamlFingerprint(environment).ToKey();
                EnsureStartupGuardReconciledLocked(environment, fingerprintKey);

                if (!_xamlGuardStore.TryLoad(out var guardState))
                {
                    return (
                        Superseded: false,
                        FallbackNotice: (string?)TaskbarXamlGuardRules.PersistenceFailedUserMessage,
                        FingerprintKey: fingerprintKey,
                        ExplorerStartUtcTicks: explorerStart,
                        PidExhaustedFallback: false);
                }

                if (TaskbarXamlGuardRules.ClearTrippedIfKeyChanged(guardState, fingerprintKey))
                {
                    _ = _xamlGuardStore.TrySave(guardState);
                }

                var isTripped = TaskbarXamlGuardRules.IsTrippedForKey(guardState, fingerprintKey);
                _isXamlTransparentTripped = isTripped;
                var isPidExhausted = _attemptedExplorers.Contains((explorer, explorerStart))
                    || TaskbarXamlGuardRules.HasAttemptedExplorer(guardState, explorer, explorerStart);

                var guardedAssessment = TaskbarCompatibility.Assess(
                    TaskbarMode.Transparent,
                    environment with
                    {
                        IsXamlKeyTripped = isTripped,
                        IsExplorerPidExhausted = isPidExhausted
                    });
                if (guardedAssessment.SubstituteMode == TaskbarMode.Blur)
                {
                    var pidExhaustedOnly = !isTripped
                        && isPidExhausted
                        && !TaskbarCompatibility.IsKnownBadTransparentVersion(
                            environment.WindowsBuild,
                            environment.WindowsUpdateRevision);
                    return (
                        Superseded: false,
                        FallbackNotice: (string?)guardedAssessment.Reason,
                        FingerprintKey: fingerprintKey,
                        ExplorerStartUtcTicks: explorerStart,
                        PidExhaustedFallback: pidExhaustedOnly);
                }

                return (
                    Superseded: false,
                    FallbackNotice: (string?)null,
                    FingerprintKey: fingerprintKey,
                    ExplorerStartUtcTicks: explorerStart,
                    PidExhaustedFallback: false);
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (gateCheck.Superseded || _disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }

        if (gateCheck.FallbackNotice is { } blockedNotice)
        {
            await WaitBrieflyForTaskbarsAsync(cancellationToken);
            await ApplyAccentAsync(
                TaskbarMode.Blur,
                TaskbarNativeMethods.AccentEnableBlurBehind,
                turnOnSystemTransparency: true,
                notice: blockedNotice,
                version,
                cancellationToken);
            if (gateCheck.PidExhaustedFallback
                && ActiveMode == TaskbarMode.Blur
                && !_disposed
                && version == Volatile.Read(ref _requestVersion))
            {
                _pidExhaustedExplorer = (explorer, gateCheck.ExplorerStartUtcTicks);
            }
            return;
        }

        var explorerStartUtcTicks = gateCheck.ExplorerStartUtcTicks;
        var fingerprintKey = gateCheck.FingerprintKey;
        var xamlSession = new TaskbarXamlSession(
            Path.GetDirectoryName(_checkpointPath)!,
            explorer,
            _ops.ReadTaskbarIdentity);
        _xamlSession = xamlSession;

        // The record says what to undo before the effect itself is turned on;
        // the effect is only claimed when the app was the one switching it on.
        var originalTransparency = _ops.IsSystemTransparencyEnabled() ? (bool?)null : false;
        var checkpoint = new TaskbarCheckpoint
        {
            XamlSessionName = xamlSession.MappingName,
            XamlExplorerProcessId = explorer,
            OriginalSystemTransparency = originalTransparency
        };
        var prepOutcome = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (Superseded: true, TransparencyOk: false);
                }
                WriteCheckpoint(checkpoint);
                if (originalTransparency == false && !_ops.TryWriteSystemTransparency(true))
                {
                    return (Superseded: false, TransparencyOk: false);
                }
                return (Superseded: false, TransparencyOk: true);
            }
        });
        if (prepOutcome.Superseded || _disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }
        if (!prepOutcome.TransparencyOk)
        {
            await RestoreActiveAsync();
            SetStatus(TaskbarMode.SystemDefault, "未能开启 Windows 透明效果，保持系统默认");
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var taskbarCount = await Task.Run(() => _ops.FindTaskbars().Count, cancellationToken);
        if (_ops.ReadTaskbarIdentity().ProcessId != explorer || !IsSameExplorerAlive(explorer, explorerStartUtcTicks))
        {
            throw new InvalidOperationException("资源管理器正在重建任务栏");
        }

        // Persist the pre-injection attempt record atomically BEFORE calling InitializeXamlDiagnosticsEx.
        var preInjection = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (Superseded: true, Recorded: false, Notice: string.Empty, PidExhaustedFallback: false);
                }

                if (_attemptedExplorers.Contains((explorer, explorerStartUtcTicks)))
                {
                    return (Superseded: false, Recorded: false, Notice: TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage, PidExhaustedFallback: true);
                }

                var pendingAttempt = new TaskbarXamlPendingAttempt(
                    fingerprintKey,
                    explorer,
                    explorerStartUtcTicks,
                    _ops.CurrentHostPid(),
                    _ops.UtcNowTicks());
                if (!_xamlGuardStore.TryRecordPreInjectionAttempt(pendingAttempt, out var blocked))
                {
                    _isXamlTransparentTripped = blocked.BlockReason == TaskbarXamlGuardBlockReason.Tripped;
                    return (
                        Superseded: false,
                        Recorded: false,
                        Notice: blocked.UserMessage,
                        PidExhaustedFallback: blocked.BlockReason == TaskbarXamlGuardBlockReason.ExplorerPidExhausted);
                }

                _attemptedExplorers.Add((explorer, explorerStartUtcTicks));
                _pendingXamlAttempt = pendingAttempt;
                return (Superseded: false, Recorded: true, Notice: string.Empty, PidExhaustedFallback: false);
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (preInjection.Superseded || _disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }

        if (!preInjection.Recorded)
        {
            await RestoreActiveAsync();
            if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
            await WaitBrieflyForTaskbarsAsync(cancellationToken);
            await ApplyAccentAsync(
                TaskbarMode.Blur,
                TaskbarNativeMethods.AccentEnableBlurBehind,
                turnOnSystemTransparency: true,
                notice: preInjection.Notice,
                version,
                cancellationToken);
            if (preInjection.PidExhaustedFallback
                && ActiveMode == TaskbarMode.Blur
                && !_disposed
                && version == Volatile.Read(ref _requestVersion))
            {
                _pidExhaustedExplorer = (explorer, explorerStartUtcTicks);
            }
            return;
        }

        string? tripReason = null;
        try
        {
            var connectForTests = _ops.ConnectXamlForTests is { } hook
                ? new Func<int>(() => hook(xamlSession))
                : null;
            await xamlSession.StartAsync(
                taskbarCount,
                cancellationToken,
                connectForTests,
                _ops.XamlTargetWaitTimeoutForTests);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }

            var postIdentity = _ops.ReadTaskbarIdentity();
            var postExplorerAlive = IsSameExplorerAlive(explorer, explorerStartUtcTicks);
            if (!postExplorerAlive
                || xamlSession.ObservedExplorerChangedDuringConnect
                || xamlSession.ExplorerProcessId != explorer
                || postIdentity.ProcessId != explorer)
            {
                tripReason = "ExplorerExitedDuringConnect";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!IsSameExplorerAlive(explorer, explorerStartUtcTicks)
                || xamlSession.ObservedExplorerChangedDuringConnect)
            {
                TripXamlGuard(fingerprintKey, "ExplorerExitedDuringCanceledConnect");
            }
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var explorerExited = !IsSameExplorerAlive(explorer, explorerStartUtcTicks)
                || xamlSession.ObservedExplorerChangedDuringConnect;
            if (cancellationToken.IsCancellationRequested || _disposed || version != Volatile.Read(ref _requestVersion))
            {
                if (explorerExited)
                {
                    TripXamlGuard(fingerprintKey, "ExplorerExitedDuringCanceledConnect");
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                return;
            }
            Debug.WriteLine($"XAML 任务栏透明启用失败，触发熔断回退模糊：{exception}");
            tripReason = explorerExited
                ? "ExplorerExitedDuringConnect"
                : exception.GetType().Name;
        }

        if (tripReason is not null)
        {
            TripXamlGuard(fingerprintKey, tripReason);
            await RestoreActiveAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            await WaitBrieflyForTaskbarsAsync(cancellationToken);
            await ApplyAccentAsync(
                TaskbarMode.Blur,
                TaskbarNativeMethods.AccentEnableBlurBehind,
                turnOnSystemTransparency: true,
                notice: TaskbarXamlGuardRules.TrippedUserMessage,
                version,
                cancellationToken);
            return;
        }

        EnsureMessageWindow();
        _explorerProcessId = explorer;
        _explorerStartUtcTicks = explorerStartUtcTicks;
        _keepAliveTimer.Start();
        SetStatus(TaskbarMode.Transparent, string.Empty);
    }

    private void EnsureStartupGuardReconciledLocked(TaskbarEnvironment environment, string? fingerprintKey = null)
    {
        if (_startupGuardReconciled)
        {
            return;
        }

        var key = fingerprintKey ?? _ops.ReadXamlFingerprint(environment).ToKey();
        if (!_xamlGuardStore.TryReconcileStartup(
                _ops.CurrentHostPid(),
                IsSameExplorerAlive,
                _ops.UtcNowTicks(),
                out var state,
                key))
        {
            return;
        }

        _startupGuardReconciled = true;
        foreach (var attempted in state.AttemptedExplorers)
        {
            _attemptedExplorers.Add((attempted.ExplorerPid, attempted.ExplorerStartUtcTicks));
        }
        _isXamlTransparentTripped = TaskbarXamlGuardRules.IsTrippedForKey(state, key);
    }

    private bool IsSameExplorerAlive(uint explorerPid, long expectedStartUtcTicks)
    {
        if (explorerPid == 0 || !_ops.IsProcessRunning(explorerPid))
        {
            return false;
        }

        if (expectedStartUtcTicks > 0)
        {
            var actualStart = _ops.ReadExplorerStartUtcTicks(explorerPid);
            if (actualStart is null || actualStart.Value != expectedStartUtcTicks)
            {
                return false;
            }
        }

        return true;
    }

    private void TripXamlGuard(string fingerprintKey, string reason)
    {
        lock (_systemWriteLock)
        {
            _pendingXamlAttempt = null;
            _confirmingXamlAttempt = null;
            _xamlGuardStore.Trip(fingerprintKey, reason, _ops.UtcNowTicks());
            _isXamlTransparentTripped = true;
        }
    }

    private async Task WaitBrieflyForTaskbarsAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (_ops.FindTaskbars().Count > 0)
            {
                return;
            }
            await Task.Delay(200, cancellationToken);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _requestVersion);
        _applyCancellation?.Cancel();
        _reconcileCancellation?.Cancel();
        _xamlSession?.RequestStop();
        try
        {
            RestoreActive();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"任务栏恢复失败：{exception}");
        }
        _messageWindow?.Dispose();
        _messageWindow = null;
    }

    private bool HoldsAccent => _heldAccent != TaskbarNativeMethods.AccentDisabled;

    // Holds a window accent on the native taskbars: blur on either Windows, and on
    // Windows 10 also transparency. The checkpoint's TransparencyApplied restores both,
    // because a restore always sets the accent back to disabled.
    private async Task ApplyAccentAsync(
        TaskbarMode mode,
        int accent,
        bool turnOnSystemTransparency,
        string notice,
        int version,
        CancellationToken cancellationToken)
    {
        var originalTransparency = turnOnSystemTransparency && !_ops.IsSystemTransparencyEnabled() ? (bool?)false : null;
        var prep = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (Superseded: true, TransparencyOk: false, Taskbars: (List<nint>?)null);
                }
                WriteCheckpoint(new TaskbarCheckpoint
                {
                    TransparencyApplied = true,
                    OriginalSystemTransparency = originalTransparency
                });
                if (originalTransparency == false && !_ops.TryWriteSystemTransparency(true))
                {
                    TryDelete(_checkpointPath);
                    return (Superseded: false, TransparencyOk: false, Taskbars: (List<nint>?)null);
                }
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (Superseded: true, TransparencyOk: true, Taskbars: (List<nint>?)null);
                }
                return (Superseded: false, TransparencyOk: true, Taskbars: _ops.FindTaskbars());
            }
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (prep.Superseded || _disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }
        if (!prep.TransparencyOk)
        {
            SetStatus(TaskbarMode.SystemDefault, "未能开启 Windows 透明效果，保持系统默认");
            return;
        }
        _taskbars = prep.Taskbars!;
        if (_ops.TrySetAccent(_taskbars, accent, out var error))
        {
            _heldAccent = accent;
            EnsureMessageWindow();
            StartKeepingTransparent();
            SetStatus(mode, notice);
            return;
        }

        // Keep the checkpoint when the rollback itself fails, so the next start retries.
        var rolledBack = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_ops.TrySetAccent(_taskbars, TaskbarNativeMethods.AccentDisabled, out _))
                {
                    if (originalTransparency == false && _ops.IsSystemTransparencyEnabled())
                    {
                        _ = _ops.TryWriteSystemTransparency(false);
                    }
                    TryDelete(_checkpointPath);
                    return true;
                }
                return false;
            }
        });
        if (_disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }
        if (rolledBack)
        {
            SetStatus(TaskbarMode.SystemDefault, $"无法设置任务栏外观：{error}");
            return;
        }
        SetStatus(TaskbarMode.SystemDefault, $"无法设置任务栏外观，也未能完全恢复：{error}。下次启动时会再次恢复");
    }

    private async Task ApplyAutoHideAsync(int version, CancellationToken cancellationToken)
    {
        if (await Task.Run(_ops.GetAutoHide, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            // Already hidden by the user; nothing of ours to restore later.
            _autoHideTaskbar = _ops.ReadTaskbarIdentity();
            EnsureMessageWindow();
            _keepAliveTimer.Start();
            SetStatus(TaskbarMode.SmartHide, string.Empty);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var applied = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (Written: false, Succeeded: false);
                }
                WriteCheckpoint(new TaskbarCheckpoint { AutoHideApplied = true, OriginalAutoHide = false });
                if (_ops.SetAutoHide(true))
                {
                    return (Written: true, Succeeded: true);
                }
                TryDelete(_checkpointPath);
                return (Written: true, Succeeded: false);
            }
        });
        if (!applied.Written || _disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }
        if (applied.Succeeded)
        {
            _autoHideTaskbar = _ops.ReadTaskbarIdentity();
            _ownsAutoHide = true;
            EnsureMessageWindow();
            _keepAliveTimer.Start();
            SetStatus(TaskbarMode.SmartHide, string.Empty);
            return;
        }

        SetStatus(TaskbarMode.SystemDefault, "Windows 没有接受任务栏自动隐藏设置");
    }

    private bool RestoreActive()
    {
        StopReapplying();
        ActiveMode = TaskbarMode.SystemDefault;
        return RestoreActiveCore();
    }

    private Task<bool> RestoreActiveAsync()
    {
        StopReapplying();
        ActiveMode = TaskbarMode.SystemDefault;
        return Task.Run(RestoreActiveCore);
    }

    private bool RestoreActiveCore()
    {
        lock (_systemWriteLock)
        {
            var session = _xamlSession;
            var pending = _pendingXamlAttempt;
            try
            {
                var restored = RecoverFromCheckpoint(_checkpointPath, _ops, session);
                if (pending is not null && ReferenceEquals(_pendingXamlAttempt, pending))
                {
                    _pendingXamlAttempt = null;
                    if (ReferenceEquals(_confirmingXamlAttempt, pending))
                    {
                        _confirmingXamlAttempt = null;
                    }
                    var explorerAlive = IsSameExplorerAlive(pending.ExplorerPid, pending.ExplorerStartUtcTicks);
                    if (_xamlGuardStore.CancelPendingOnCleanStop(pending, explorerAlive, _ops.UtcNowTicks(), out var tripped)
                        && tripped)
                    {
                        _isXamlTransparentTripped = true;
                    }
                }
                if (!restored)
                {
                    var env = _ops.ReadEnvironment(false);
                    var key = _ops.ReadXamlFingerprint(env).ToKey();
                    if (TaskbarXamlGuardRules.IsTrippedForKey(_xamlGuardStore.Load(), key))
                    {
                        _isXamlTransparentTripped = true;
                    }
                }
                return restored;
            }
            finally
            {
                // Keep the stopped lease while this host's native connection is still
                // in flight, so a later request also waits for that call to finish.
                if (session?.HasPendingConnection != true || _disposed)
                {
                    session?.Dispose();
                    _xamlSession = null;
                }
            }
        }
    }

    private static bool Restore(string checkpointPath, TaskbarCheckpoint checkpoint,
        TaskbarPlatformOps ops, TaskbarXamlSession? liveSession)
    {
        if (checkpoint.XamlSessionName is { } name)
        {
            TaskbarXamlRestoreResult result;
            if (liveSession is not null && liveSession.MappingName == name)
            {
                result = liveSession.Restore(ops.IsProcessRunning);
            }
            else if (checkpoint.XamlRestoreFailed && checkpoint.XamlExplorerProcessId is { } failedExplorer)
            {
                if (ops.IsProcessRunning(failedExplorer)) return false;
                result = TaskbarXamlRestoreResult.Restored;
            }
            else
            {
                result = TaskbarXamlSession.Restore(name);
            }

            if (result == TaskbarXamlRestoreResult.Failed)
            {
                var explorer = liveSession?.ExplorerProcessId ?? checkpoint.XamlExplorerProcessId
                    ?? ops.ReadTaskbarIdentity().ProcessId;
                checkpoint.XamlExplorerProcessId = explorer != 0 ? explorer : null;
                checkpoint.XamlRestoreFailed = true;
                WriteCheckpoint(checkpointPath, checkpoint);
                var guardDirectory = Path.GetDirectoryName(checkpointPath);
                if (!string.IsNullOrEmpty(guardDirectory))
                {
                    var guardStore = new TaskbarXamlGuardStore(
                        TaskbarXamlGuardStore.PathForDataDirectory(guardDirectory));
                    var env = ops.ReadEnvironment(false);
                    var fingerprintKey = ops.ReadXamlFingerprint(env).ToKey();
                    guardStore.Trip(fingerprintKey, "RestoreFailed", ops.UtcNowTicks());
                }
                return false;
            }
            if (result == TaskbarXamlRestoreResult.Unconfirmed) return false;

            // A later system transparency retry no longer depends on the XAML lease.
            checkpoint.XamlExplorerProcessId = null;
            checkpoint.XamlRestoreFailed = false;
            checkpoint.XamlSessionName = null;
            WriteCheckpoint(checkpointPath, checkpoint);
        }
        var restored = true;
        if (checkpoint.AutoHideApplied && !ops.HasTaskbarWindow())
        {
            // Without the taskbar window Windows reports "not hidden", which is not the
            // user's choice: keep the checkpoint and try again once Explorer is up.
            restored = false;
        }
        var plan = TaskbarRecovery.Plan(checkpoint, ops.GetAutoHide());
        if (plan.ResetTransparency)
        {
            restored &= ops.TrySetAccent(ops.FindTaskbars(), TaskbarNativeMethods.AccentDisabled, out _);
        }
        if (plan.ResetSystemTransparency && ops.IsSystemTransparencyEnabled())
        {
            // Only when the effect is still on: if the user turned it off themselves,
            // the value to restore to is already in place.
            restored &= ops.TryWriteSystemTransparency(false);
        }
        if (plan.SetAutoHide is { } autoHide && ops.HasTaskbarWindow())
        {
            restored &= ops.SetAutoHide(autoHide);
        }
        return restored;
    }

    // Explorer puts its own material back when the Start menu or another shell surface
    // opens, and recreates the taskbar on restart, display or theme changes. There is no
    // API to read the current material, so transparency is re-applied after such events
    // and on a slow keep-alive tick.
    private void StartKeepingTransparent()
    {
        if (_winEventSubscriptions.Count == 0)
        {
            Hook(TaskbarNativeMethods.EventSystemForeground, TaskbarNativeMethods.EventSystemForeground);
            Hook(TaskbarNativeMethods.EventObjectShow, TaskbarNativeMethods.EventObjectHide);
            Hook(TaskbarNativeMethods.EventObjectCloaked, TaskbarNativeMethods.EventObjectUncloaked);
        }
        _keepAliveTimer.Start();
    }

    private void StopReapplying()
    {
        _heldAccent = TaskbarNativeMethods.AccentDisabled;
        _pidExhaustedExplorer = null;
        _autoHideTaskbar = default;
        _ownsAutoHide = false;
        _autoHideRecoveryAttempts = 0;
        _reapplyTimer.Stop();
        _keepAliveTimer.Stop();
        foreach (var subscription in _winEventSubscriptions)
        {
            subscription.Dispose();
        }
        _winEventSubscriptions.Clear();
    }

    private void Hook(uint eventMin, uint eventMax)
    {
        var subscription = _pump.Subscribe(
            eventMin,
            eventMax,
            static message => ShouldForwardWinEvent(message),
            OnBackgroundWinEvent);
        if (subscription.IsActive)
        {
            _winEventSubscriptions.Add(subscription);
        }
        else
        {
            subscription.Dispose();
        }
    }

    internal static bool ShouldForwardWinEvent(in Services.WinEventMessage message)
    {
        if (message.EventType == TaskbarNativeMethods.EventSystemForeground)
        {
            return message.ChildId == 0 && message.ObjectId == TaskbarNativeMethods.ObjidWindow;
        }
        return Services.BackgroundWinEventPump.IsTopLevelWindowEvent(message);
    }

    private void OnBackgroundWinEvent(Services.WinEventMessage message)
    {
        if (_disposed || !HoldsAccent)
        {
            return;
        }
        Services.UiDiagnostics.Hit(Services.UiActivity.TaskbarEvent);
        if (Interlocked.CompareExchange(ref _winEventQueued, 1, 0) != 0)
        {
            return;
        }
        var dispatcher = _reapplyTimer.Dispatcher;
        if (dispatcher.HasShutdownStarted)
        {
            Interlocked.Exchange(ref _winEventQueued, 0);
            return;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Background, HandleCoalescedWinEvent);
    }

    private void HandleCoalescedWinEvent()
    {
        Interlocked.Exchange(ref _winEventQueued, 0);
        if (_disposed || !HoldsAccent)
        {
            return;
        }

        // Fast-path only touches cached taskbar handles; full FindTaskbars() recovery
        // runs on the debounced timer tick rather than synchronously on event bursts.
        var now = DateTime.UtcNow;
        if (_taskbars.Count > 0 && now - _lastEventReapply >= MinimumEventReapplyInterval)
        {
            _lastEventReapply = now;
            if (TrySetAccent(_taskbars, _heldAccent, out _))
            {
                _breaker.RecordSuccess();
            }
        }
        _reapplyTimer.Stop();
        _reapplyTimer.Start();
    }

    private void KeepAlive()
    {
        if (++_keepAliveTicks % CompetitorCheckTicks == 0
            && _ops.ReadEnvironment(true).CompetingCustomizer is { } customizer)
        {
            // Another tool now owns the taskbar; stop without resetting its appearance.
            var wasSmartHide = ActiveMode == TaskbarMode.SmartHide;
            if (_xamlSession is not null || wasSmartHide)
            {
                StopReapplying();
                _inFlightCompetitorRollback = RestoreRuntimeAsync(
                    $"{customizer} 正在调整任务栏，冰蓝桌面已停止调整",
                    $"{customizer} 正在调整任务栏，冰蓝桌面已停止调整，等待任务栏恢复确认");
                return;
            }

            var takeoverVersion = Interlocked.Increment(ref _requestVersion);
            _applyCancellation?.Cancel();
            _reconcileCancellation?.Cancel();
            StopReapplying();
            // Only the effect this app switched on goes back; the other tool keeps the taskbar.
            bool needsTransparencyRollback;
            lock (_systemWriteLock)
            {
                var recorded = File.Exists(_checkpointPath) ? ReadCheckpoint(_checkpointPath) : null;
                needsTransparencyRollback = recorded?.OriginalSystemTransparency == false;
                if (needsTransparencyRollback)
                {
                    // Clear TransparencyApplied before yielding so crash/exit recovery never resets
                    // the third-party tool's accent, while retaining OriginalSystemTransparency=false
                    // until the registry rollback actually succeeds.
                    WriteCheckpoint(new TaskbarCheckpoint
                    {
                        TransparencyApplied = false,
                        AutoHideApplied = false,
                        OriginalSystemTransparency = false
                    });
                }
                else
                {
                    TryDelete(_checkpointPath);
                }
            }

            if (needsTransparencyRollback)
            {
                _inFlightCompetitorRollback = Task.Run(() =>
                {
                    lock (_systemWriteLock)
                    {
                        if (_disposed || takeoverVersion != Volatile.Read(ref _requestVersion))
                        {
                            return;
                        }
                        if (!_ops.IsSystemTransparencyEnabled() || _ops.TryWriteSystemTransparency(false))
                        {
                            TryDelete(_checkpointPath);
                        }
                    }
                });
            }
            SetStatus(TaskbarMode.SystemDefault, $"{customizer} 正在调整任务栏，冰蓝桌面已停止调整");
            return;
        }

        if (_xamlSession is not null && ActiveMode == TaskbarMode.Transparent)
        {
            var environment = _ops.ReadEnvironment(false);
            if (!environment.IsSystemTransparencyEnabled)
            {
                // The user turned the transparency effects off while we held the mode.
                // Step aside; the restore leaves the off value alone and only clears
                // what the app itself switched on.
                _ = RestoreRuntimeAsync(
                    "Windows 透明效果已被关闭，已恢复系统默认；重新选择“透明”会自动重新开启",
                    "Windows 透明效果已被关闭，已停止调整；下次启动时会核对恢复状态");
                return;
            }

            var compatibility = TaskbarCompatibility.Assess(TaskbarMode.Transparent, environment);
            if (!compatibility.IsSupported)
            {
                StopReapplying();
                _ = RestoreRuntimeAsync(compatibility.Reason, "已停止调整，等待任务栏恢复确认");
                return;
            }
            var currentIdentity = _ops.ReadTaskbarIdentity();
            if (HandlePendingXamlStability(currentIdentity))
            {
                return;
            }
            if (TryReconnectXaml(currentIdentity.ProcessId))
            {
                return;
            }
            if (_xamlSession?.HasNativeError == true)
            {
                var key = _pendingXamlAttempt?.FingerprintKey ?? _ops.ReadXamlFingerprint(environment).ToKey();
                TripAndFallbackToBlur(key, "XamlNativeError");
                return;
            }
            if (_xamlSession?.IsActive != true && _breaker.RecordFailure())
            {
                if (_pendingXamlAttempt is { } pending)
                {
                    TripAndFallbackToBlur(pending.FingerprintKey, "XamlSessionInactiveDuringStabilityWindow");
                    return;
                }
                StopReapplying();
                _ = RestoreRuntimeAsync("任务栏背景不可用，已恢复系统默认",
                    "任务栏背景不可用，已停止调整；下次启动时会核对恢复状态");
            }
            else if (_xamlSession?.IsActive == true) _breaker.RecordSuccess();
            return;
        }

        if (TryRetryTransparentAfterPidExhaustedExplorerRestart())
        {
            return;
        }

        Reapply();
    }

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"任务栏适配异常：{exception}");
            var restored = false;
            try
            {
                restored = RestoreActive();
            }
            catch (Exception restoreException) when (restoreException is not OutOfMemoryException)
            {
                Debug.WriteLine($"任务栏恢复失败：{restoreException}");
            }
            SetStatus(
                TaskbarMode.SystemDefault,
                restored ? "任务栏适配出错，已恢复系统默认" : "任务栏适配出错，下次启动时恢复");
        }
    }

    private void Reapply()
    {
        if (_disposed)
        {
            return;
        }
        if (ActiveMode == TaskbarMode.SmartHide)
        {
            ReconcileAutoHide();
            return;
        }
        if (!HoldsAccent)
        {
            return;
        }

        if (_ops.TrySetAccent(_taskbars, _heldAccent, out _))
        {
            _breaker.RecordSuccess();
            return;
        }

        _taskbars = _ops.FindTaskbars();
        if (_ops.TrySetAccent(_taskbars, _heldAccent, out var error))
        {
            _breaker.RecordSuccess();
            return;
        }

        if (_breaker.RecordFailure())
        {
            _ = RestoreRuntimeAsync(
                $"任务栏外观多次未能保持，已恢复系统默认：{error}",
                $"任务栏外观多次未能保持，下次启动时恢复：{error}");
            return;
        }

        _reapplyTimer.Start();
    }

    private void EnsureMessageWindow()
    {
        if (_messageWindow is not null)
        {
            return;
        }

        // A hidden top-level window receives the TaskbarCreated broadcast.
        _messageWindow = new HwndSource(new HwndSourceParameters("BingLan.TaskbarWatcher")
        {
            WindowStyle = WsPopup,
            Width = 0,
            Height = 0
        });
        _messageWindow.AddHook(WatchTaskbar);
    }

    private nint WatchTaskbar(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        var taskbarCreated = _taskbarCreatedMessage != 0 && (uint)message == _taskbarCreatedMessage;
        if (_disposed || (!taskbarCreated && message is not (
                TaskbarNativeMethods.WmSettingChange or TaskbarNativeMethods.WmThemeChanged
                or TaskbarNativeMethods.WmDwmColorizationColorChanged or TaskbarNativeMethods.WmDisplayChange)))
        {
            return 0;
        }

        _taskbarCreatedPending |= taskbarCreated;
        _settingChangePending |= message == TaskbarNativeMethods.WmSettingChange;
        if (!_shellNotificationQueued)
        {
            // Explorer can be waiting for this broadcast to return. Subscribers and
            // taskbar reads must run after the window procedure has returned.
            _shellNotificationQueued = true;
            _reapplyTimer.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                () => _ = ProcessShellNotificationAsync());
        }
        return 0;
    }

    private async Task ProcessShellNotificationAsync()
    {
        var ready = false;
        try
        {
            for (var attempt = 0; attempt < AutoHideRecoveryAttemptCount && !_disposed; attempt++)
            {
                if (await Task.Run(_ops.IsTaskbarResponsive))
                {
                    ready = true;
                    break;
                }
                if (attempt < AutoHideRecoveryAttemptCount - 1)
                {
                    await Task.Delay(ReapplyDelay);
                }
            }
        }
        finally
        {
            _shellNotificationQueued = false;
        }
        var taskbarCreated = _taskbarCreatedPending;
        var settingsChanged = _settingChangePending;
        _taskbarCreatedPending = false;
        _settingChangePending = false;
        if (ready && !_disposed)
        {
            Guard(() => HandleShellNotification(taskbarCreated, settingsChanged));
        }
    }

    private void HandleShellNotification(bool taskbarCreated, bool settingsChanged)
    {
        if (taskbarCreated)
        {
            ExplorerRestarted?.Invoke();
        }
        if (_xamlSession is not null && ActiveMode == TaskbarMode.Transparent && taskbarCreated)
        {
            var current = _ops.ReadTaskbarIdentity();
            if (!HandlePendingXamlStability(current))
            {
                TryReconnectXaml(current.ProcessId);
            }
        }
        else if (taskbarCreated && TryRetryTransparentAfterPidExhaustedExplorerRestart())
        {
            return;
        }
        else if (HoldsAccent)
        {
            _taskbars = [];
            _reapplyTimer.Stop();
            _reapplyTimer.Start();
        }
        else if (ActiveMode == TaskbarMode.SmartHide && (taskbarCreated || settingsChanged))
        {
            _reapplyTimer.Start();
        }
    }

    private bool HandlePendingXamlStability((nint Window, uint ProcessId) currentIdentity)
    {
        var pending = _pendingXamlAttempt;
        if (pending is null)
        {
            return false;
        }

        var currentStart = currentIdentity.ProcessId != 0
            ? (_ops.ReadExplorerStartUtcTicks(currentIdentity.ProcessId) ?? 0L)
            : 0L;
        var recordedAlive = IsSameExplorerAlive(pending.ExplorerPid, pending.ExplorerStartUtcTicks);
        var sessionActive = _xamlSession?.IsActive == true;
        var outcome = TaskbarXamlGuardRules.EvaluateLiveStability(
            pending,
            currentIdentity.ProcessId,
            currentStart,
            recordedAlive,
            sessionActive,
            _ops.UtcNowTicks());

        if (outcome == TaskbarXamlStabilityOutcome.ExplorerExited)
        {
            TripAndFallbackToBlur(pending.FingerprintKey, "ExplorerExitedWithinStabilityWindow");
            return true;
        }

        if (outcome == TaskbarXamlStabilityOutcome.ConfirmedStable)
        {
            bool shouldSchedule;
            lock (_systemWriteLock)
            {
                shouldSchedule = ReferenceEquals(_pendingXamlAttempt, pending)
                    && !ReferenceEquals(_confirmingXamlAttempt, pending);
                if (shouldSchedule)
                {
                    _confirmingXamlAttempt = pending;
                }
            }
            if (shouldSchedule)
            {
                _ = Task.Run(() =>
                {
                    lock (_systemWriteLock)
                    {
                        try
                        {
                            if (ReferenceEquals(_pendingXamlAttempt, pending))
                            {
                                _xamlGuardStore.ConfirmStability(pending);
                                _pendingXamlAttempt = null;
                            }
                        }
                        finally
                        {
                            if (ReferenceEquals(_confirmingXamlAttempt, pending))
                            {
                                _confirmingXamlAttempt = null;
                            }
                        }
                    }
                });
            }
        }

        return false;
    }

    private void TripAndFallbackToBlur(string fingerprintKey, string reason)
    {
        StopReapplying();
        TripXamlGuard(fingerprintKey, reason);
        _inFlightXamlFallback = ApplyAsync(TaskbarMode.Transparent, forceReapply: true);
    }

    private bool TryReconnectXaml(uint explorer)
    {
        if (explorer == 0 || explorer == _explorerProcessId) return false;
        _explorerProcessId = explorer;
        _explorerStartUtcTicks = _ops.ReadExplorerStartUtcTicks(explorer) ?? 0L;
        _ = ApplyAsync(TaskbarMode.Transparent, forceReapply: true);
        return true;
    }

    private bool TryRetryTransparentAfterPidExhaustedExplorerRestart()
    {
        if (_pidExhaustedExplorer is not { } exhausted || _isXamlTransparentTripped || ActiveMode != TaskbarMode.Blur)
        {
            return false;
        }

        var current = _ops.ReadTaskbarIdentity();
        if (current.ProcessId == 0)
        {
            return false;
        }

        var currentStart = _ops.ReadExplorerStartUtcTicks(current.ProcessId) ?? 0L;
        if (current.ProcessId == exhausted.Pid && currentStart == exhausted.StartUtcTicks)
        {
            return false;
        }

        _pidExhaustedExplorer = null;
        _inFlightXamlFallback = ApplyAsync(TaskbarMode.Transparent, forceReapply: true);
        return true;
    }

    private async Task CheckAutoHideTakeoverAsync(int version, CancellationToken cancellationToken)
    {
        // No taskbar window (Explorer restarting) reads as "not hidden"; wait for the next change.
        var taskbar = _ops.ReadTaskbarIdentity();
        if (taskbar.Window == 0 || !_ops.HasTaskbarWindow()
            || await Task.Run(_ops.GetAutoHide, cancellationToken)
            || _disposed || cancellationToken.IsCancellationRequested
            || version != Volatile.Read(ref _requestVersion)
            || _ops.ReadTaskbarIdentity() != taskbar)
        {
            return;
        }

        // The user switched auto-hide off in Windows; that choice now wins.
        lock (_systemWriteLock)
        {
            TryDelete(_checkpointPath);
        }
        StopReapplying();
        SetStatus(TaskbarMode.SystemDefault, string.Empty);
        AutoHideTakenOver?.Invoke();
    }

    private bool _reconcilingAutoHide;

    private async Task RestoreRuntimeAsync(string restoredMessage, string pendingMessage)
    {
        var version = Interlocked.Increment(ref _requestVersion);
        _applyCancellation?.Cancel();
        _reconcileCancellation?.Cancel();
        var entered = false;
        var restored = false;
        try
        {
            await _applyGate.WaitAsync();
            entered = true;
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            restored = await RestoreActiveAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"任务栏异步恢复失败：{exception}");
        }
        finally
        {
            if (entered) _applyGate.Release();
        }
        if (_disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }
        SetStatus(TaskbarMode.SystemDefault, restored ? restoredMessage : pendingMessage);
    }

    internal void RunKeepAliveForTests(int? forceTickCount = null)
    {
        if (forceTickCount is { } tick)
        {
            _keepAliveTicks = tick;
        }
        Guard(KeepAlive);
    }

    internal Task WaitForPendingRollbackForTests() => _inFlightCompetitorRollback ?? Task.CompletedTask;

    internal Task WaitForPendingReconcileForTests() => _inFlightReconcileAutoHide ?? Task.CompletedTask;

    internal Task WaitForPendingXamlFallbackForTests() => _inFlightXamlFallback ?? Task.CompletedTask;

    internal bool IsKeepAliveTimerEnabledForTests => _keepAliveTimer.IsEnabled;

    internal Task ReconcileAutoHideForTestsAsync() => ReconcileAutoHideAsync();

    private void ReconcileAutoHide()
    {
        if (_disposed || _reconcilingAutoHide || ActiveMode != TaskbarMode.SmartHide)
        {
            return;
        }
        _inFlightReconcileAutoHide = ReconcileAutoHideAsync();
    }

    private async Task ReconcileAutoHideAsync()
    {
        _reconcilingAutoHide = true;
        var version = Volatile.Read(ref _requestVersion);
        _reconcileCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _reconcileCancellation = cancellation;
        var entered = false;
        try
        {
            await _applyGate.WaitAsync(cancellation.Token);
            entered = true;
            if (_disposed
                || cancellation.IsCancellationRequested
                || version != Volatile.Read(ref _requestVersion)
                || ActiveMode != TaskbarMode.SmartHide)
            {
                return;
            }

            var taskbar = _ops.ReadTaskbarIdentity();
            if (_autoHideRecoveryAttempts == 0)
            {
                if (taskbar.Window != 0 && taskbar == _autoHideTaskbar)
                {
                    await CheckAutoHideTakeoverAsync(version, cancellation.Token);
                    return;
                }
                _autoHideRecoveryAttempts = AutoHideRecoveryAttemptCount;
            }
            var ownsAutoHide = _ownsAutoHide;
            var recovered = taskbar.Window != 0
                && await Task.Run(() =>
                {
                    lock (_systemWriteLock)
                    {
                        if (_disposed
                            || cancellation.IsCancellationRequested
                            || version != Volatile.Read(ref _requestVersion))
                        {
                            return false;
                        }
                        return _ops.GetAutoHide() || (ownsAutoHide && _ops.SetAutoHide(true));
                    }
                });
            if (_disposed
                || cancellation.IsCancellationRequested
                || version != Volatile.Read(ref _requestVersion)
                || ActiveMode != TaskbarMode.SmartHide)
            {
                return;
            }
            if (recovered)
            {
                _autoHideTaskbar = taskbar;
                _autoHideRecoveryAttempts = 0;
                return;
            }
            if (--_autoHideRecoveryAttempts > 0)
            {
                _reapplyTimer.Start();
                return;
            }

            if (!_ownsAutoHide && taskbar.Window != 0)
            {
                _autoHideTaskbar = taskbar;
                await CheckAutoHideTakeoverAsync(version, cancellation.Token);
                return;
            }
            var restored = await RestoreActiveAsync();
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            SetStatus(TaskbarMode.SystemDefault, restored
                ? "Explorer 重启后未能恢复任务栏自动隐藏，已恢复系统默认"
                : "Explorer 重启后未能恢复任务栏自动隐藏，下次启动时会再次核对");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"任务栏自动隐藏恢复异常：{exception}");
        }
        finally
        {
            if (entered) _applyGate.Release();
            if (ReferenceEquals(_reconcileCancellation, cancellation)) _reconcileCancellation = null;
            cancellation.Dispose();
            _reconcilingAutoHide = false;
        }
    }

    internal static (nint Window, uint ProcessId) ReadTaskbarIdentity()
    {
        var window = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        return window != 0 && TaskbarNativeMethods.GetWindowThreadProcessId(window, out var processId) != 0
            ? (window, processId) : default;
    }

    internal static bool IsTaskbarResponsive()
    {
        var taskbar = ReadTaskbarIdentity();
        return taskbar.Window != 0
            && DockNativeMethods.SendMessageTimeoutW(taskbar.Window, DockNativeMethods.WmNull, 0, 0,
                DockNativeMethods.SmtoAbortIfHung | SmtoErrorOnExit, TaskbarProbeTimeoutMilliseconds, out _) != 0
            && ReadTaskbarIdentity() == taskbar;
    }

    internal static bool IsProcessRunning(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return true;
        }
    }

    private void SetStatus(TaskbarMode mode, string problem)
    {
        var changed = ActiveMode != mode || !string.Equals(Problem, problem, StringComparison.Ordinal);
        ActiveMode = mode;
        Problem = problem;
        if (changed)
        {
            Services.RuntimeDiagnostics.Record(
                "Taskbar",
                string.IsNullOrEmpty(problem) ? $"mode={mode} ok" : $"mode={mode} problem={problem}");
        }
        StatusChanged?.Invoke();
    }

    private void WriteCheckpoint(TaskbarCheckpoint checkpoint) => WriteCheckpoint(_checkpointPath, checkpoint);

    private static void WriteCheckpoint(string checkpointPath, TaskbarCheckpoint checkpoint)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(checkpointPath)!);
        var temporaryPath = checkpointPath + ".tmp";
        File.WriteAllText(temporaryPath, checkpoint.Serialize());
        File.Move(temporaryPath, checkpointPath, true);
    }

    private static TaskbarCheckpoint? ReadCheckpoint(string path)
    {
        try
        {
            return TaskbarCheckpoint.Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryMove(string source, string destination)
    {
        try
        {
            File.Move(source, destination, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static bool HasTaskbarWindow() =>
        TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null) != 0;

    /// <summary>
    /// What Windows keeps for the next sign-in or Explorer restart. The live state can be
    /// off while this still says hidden; null when it cannot be read.
    /// </summary>
    internal static bool? IsAutoHideStored()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3");
            return key?.GetValue("Settings") is byte[] { Length: > 8 } settings
                ? (settings[8] & 1) != 0
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Clears the persisted Windows 11 auto-hide flag in <c>StuckRects3\Settings</c> when
    /// Explorer desynced from <c>ABM_SETSTATE(0)</c>, without altering any other bytes or bits.
    /// </summary>
    internal static bool TryClearStoredAutoHideBit()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3",
                writable: true);
            if (key?.GetValue("Settings") is not byte[] settings)
            {
                return false;
            }
            if (!TaskbarStuckRectsRules.TryClearAutoHideBit(settings, out var updated))
            {
                return false;
            }
            key.SetValue("Settings", updated, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Whether Windows currently hides the taskbar automatically.</summary>
    internal static bool IsWindowsAutoHideOn() => GetAutoHide();

    /// <summary>Turns Windows' auto-hide off on the user's explicit request.</summary>
    internal static bool TryShowTaskbarAlways() => SetAutoHide(false);

    internal static bool GetAutoHide()
    {
        var data = new TaskbarNativeMethods.AppBarData
        {
            Size = (uint)Marshal.SizeOf<TaskbarNativeMethods.AppBarData>()
        };
        var state = TaskbarNativeMethods.SHAppBarMessage(TaskbarNativeMethods.AbmGetState, ref data);
        return ((int)state & TaskbarNativeMethods.AbsAutoHide) != 0;
    }

    // Explorer applies the state asynchronously, so a read right after the write can still
    // return the old value. Waiting for it (up to about half a second) keeps the next
    // GetAutoHide from mistaking our own pending change for the user's setting.
    internal static bool SetAutoHide(bool autoHide)
    {
        if (!HasTaskbarWindow()) return false;
        var data = new TaskbarNativeMethods.AppBarData
        {
            Size = (uint)Marshal.SizeOf<TaskbarNativeMethods.AppBarData>(),
            Window = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null),
            Parameter = autoHide ? TaskbarNativeMethods.AbsAutoHide : 0
        };
        TaskbarNativeMethods.SHAppBarMessage(TaskbarNativeMethods.AbmSetState, ref data);
        var matched = false;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (GetAutoHide() == autoHide)
            {
                matched = true;
                break;
            }
            Thread.Sleep(50);
        }
        if (!matched)
        {
            matched = GetAutoHide() == autoHide;
        }
        if (!autoHide && matched && IsAutoHideStored() == true)
        {
            _ = TryClearStoredAutoHideBit();
        }
        return matched;
    }

    internal static bool TrySetAccent(IReadOnlyList<nint> taskbars, int accentState, out string error)
    {
        if (taskbars.Count == 0)
        {
            error = "没有找到任务栏";
            return false;
        }

        var policy = new TaskbarNativeMethods.AccentPolicy { State = accentState };
        var size = Marshal.SizeOf<TaskbarNativeMethods.AccentPolicy>();
        var pointer = Marshal.AllocHGlobal(size);
        var firstError = string.Empty;
        try
        {
            Marshal.StructureToPtr(policy, pointer, false);
            foreach (var taskbar in taskbars)
            {
                var data = new TaskbarNativeMethods.WindowCompositionAttributeData
                {
                    Attribute = TaskbarNativeMethods.WcaAccentPolicy,
                    Data = pointer,
                    SizeOfData = size
                };
                // A window that vanished must not keep the other monitors' taskbars from being set.
                if (!TaskbarNativeMethods.SetWindowCompositionAttribute(taskbar, ref data)
                    && firstError.Length == 0)
                {
                    firstError = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        error = firstError;
        return firstError.Length == 0;
    }

    internal static List<nint> FindTaskbars()
    {
        var taskbars = new List<nint>();
        var desktop = DockNativeMethods.GetDesktopWindow();
        foreach (var className in TaskbarClasses)
        {
            nint window = 0;
            while ((window = NativeMethods.FindWindowExW(desktop, window, className, null)) != 0)
            {
                if (IsExplorerWindow(window))
                {
                    taskbars.Add(window);
                }
            }
        }
        return taskbars;
    }

    private static bool IsExplorerWindow(nint window)
    {
        TaskbarNativeMethods.GetWindowThreadProcessId(window, out var processId);
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool IsSystemTransparencyEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("EnableTransparency") is not int value || value != 0;
    }

    /// <summary>
    /// Writes the user-level transparency effects — the same value the personalization
    /// page writes, so no elevation is needed — and broadcasts the change so it takes
    /// effect without signing out. False when Windows did not accept the value.
    /// </summary>
    internal static bool TryWriteSystemTransparency(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: true);
            key?.SetValue("EnableTransparency", enabled ? 1 : 0, RegistryValueKind.DWord);
            TaskbarNativeMethods.SendMessageTimeoutString(
                TaskbarNativeMethods.HwndBroadcast,
                (uint)TaskbarNativeMethods.WmSettingChange,
                0,
                "ImmersiveColorSet",
                TaskbarNativeMethods.SmtoAbortIfHung,
                2000,
                out _);
            return IsSystemTransparencyEnabled() == enabled;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            Debug.WriteLine($"写入系统透明效果失败：{exception.Message}");
            return false;
        }
    }
}

internal sealed class TaskbarPlatformOps
{
    internal delegate bool SetAccentDelegate(IReadOnlyList<nint> taskbars, int accentState, out string error);

    internal static TaskbarPlatformOps Live { get; } = new();

    internal Func<bool> GetAutoHide { get; init; } = TaskbarAdapter.GetAutoHide;
    internal Func<bool, bool> SetAutoHide { get; init; } = TaskbarAdapter.SetAutoHide;
    internal Func<bool> HasTaskbarWindow { get; init; } = TaskbarAdapter.HasTaskbarWindow;
    internal Func<(nint Window, uint ProcessId)> ReadTaskbarIdentity { get; init; } = TaskbarAdapter.ReadTaskbarIdentity;
    internal Func<bool> IsTaskbarResponsive { get; init; } = TaskbarAdapter.IsTaskbarResponsive;
    internal Func<uint, bool> IsProcessRunning { get; init; } = TaskbarAdapter.IsProcessRunning;
    internal Func<bool> IsSystemTransparencyEnabled { get; init; } = TaskbarAdapter.IsSystemTransparencyEnabled;
    internal Func<bool, bool> TryWriteSystemTransparency { get; init; } = TaskbarAdapter.TryWriteSystemTransparency;
    internal Func<bool, TaskbarEnvironment> ReadEnvironment { get; init; } = TaskbarAdapter.ReadEnvironment;
    internal Func<List<nint>> FindTaskbars { get; init; } = TaskbarAdapter.FindTaskbars;
    internal SetAccentDelegate TrySetAccent { get; init; } = TaskbarAdapter.TrySetAccent;
    internal Func<uint, long?> ReadExplorerStartUtcTicks { get; init; } = TaskbarAdapter.ReadExplorerStartUtcTicks;
    internal Func<TaskbarEnvironment, TaskbarXamlFingerprint> ReadXamlFingerprint { get; init; } = TaskbarAdapter.ReadXamlFingerprint;
    internal Func<long> UtcNowTicks { get; init; } = () => DateTime.UtcNow.Ticks;
    internal Func<int> CurrentHostPid { get; init; } = () => Environment.ProcessId;
    internal Func<TaskbarXamlSession, int>? ConnectXamlForTests { get; init; }
    internal TimeSpan? XamlTargetWaitTimeoutForTests { get; init; }
}

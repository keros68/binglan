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
/// (next start) and on request. On Windows 11, transparent and blur lease only Explorer's XAML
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
    private nint _resumeNotification;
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
    private TaskbarMode _requestedXamlMode = TaskbarMode.Transparent;
    private int _requestVersion;
    private int _guardResetVersion;
    private uint _explorerProcessId;
    private long _explorerStartUtcTicks;
    private bool _startupGuardReconciled;
    private bool _startupPendingChecked;
    private volatile bool _isXamlTransparentTripped;
    private volatile bool _isXamlGuardCorrupt;
    private volatile bool _retryResetAwaitingApply;
    private volatile string? _trippedFingerprintKey;
    private volatile string? _cachedFingerprintKey;
    private volatile Task? _inFlightGuardWrite;
    private volatile int _heldAccent;
    private (nint Window, uint ProcessId) _autoHideTaskbar;
    private bool _ownsAutoHide;
    private int _autoHideRecoveryAttempts;

    private static readonly object XamlFingerprintCacheLock = new();
    private static string? CachedXamlDllSha256;
    private static (uint ExplorerPid, long ExplorerStartUtcTicks, string ExplorerVersion, string TaskbarModuleVersion)? CachedShellVersions;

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
        _taskbarCreatedMessage = DockNativeMethods.RegisterWindowMessageW("TaskbarCreated");
        _reapplyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ReapplyDelay };
        _reapplyTimer.Tick += (_, _) =>
        {
            _reapplyTimer.Stop();
            Guard(Reapply);
        };
        _keepAliveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = KeepAliveInterval };
        _keepAliveTimer.Tick += (_, _) => Guard(KeepAlive);
        // A stored auto-hide flag a previous run could not clear is cleared on start, off the UI thread.
        var startupOps = _ops;
        _ = Task.Run(() => startupOps.RunStoredAutoHideCleanup());
    }

    /// <summary>The mode currently held on the taskbar.</summary>
    internal TaskbarMode ActiveMode { get; private set; } = TaskbarMode.SystemDefault;

    /// <summary>Why the requested mode is not active, or empty.</summary>
    internal string Problem { get; private set; } = string.Empty;

    /// <summary>Whether the persistent XAML circuit breaker is currently tripped for this machine fingerprint.</summary>
    internal bool IsXamlTransparentTripped => _isXamlTransparentTripped;

    /// <summary>Whether <c>taskbar-xaml-guard.json</c> was detected as corrupt and can be recovered via manual retry.</summary>
    internal bool IsXamlGuardCorrupt => _isXamlGuardCorrupt;

    /// <summary>Whether the settings UI should offer the manual "重试" recovery action.</summary>
    internal bool CanRetryXamlTransparent => _isXamlTransparentTripped || _isXamlGuardCorrupt;

    /// <summary>
    /// Asynchronously clears the tripped state (or moves a corrupt guard file aside) off the UI
    /// thread so neither file hashing nor <c>_systemWriteLock</c> can stall UI responsiveness.
    /// </summary>
    internal Task<TaskbarXamlResetOutcome> ResetXamlBreakerForCurrentKeyAsync()
    {
        Interlocked.Increment(ref _guardResetVersion);
        return Task.Run(ResetXamlBreakerForCurrentKeyCore);
    }

    /// <summary>Clears the tripped state for the current machine fingerprint so the user can retry the XAML material.</summary>
    internal bool ResetXamlBreakerForCurrentKey()
    {
        Interlocked.Increment(ref _guardResetVersion);
        return ResetXamlBreakerForCurrentKeyCore().Cleared;
    }

    private TaskbarXamlResetOutcome ResetXamlBreakerForCurrentKeyCore()
    {
        var environment = _ops.ReadEnvironment(false);
        var fingerprintKey = _ops.ReadXamlFingerprint(environment).ToKey();
        _cachedFingerprintKey = fingerprintKey;
        var explorer = _ops.ReadTaskbarIdentity().ProcessId;
        var explorerStart = explorer != 0 ? (_ops.ReadExplorerStartUtcTicks(explorer) ?? 0L) : 0L;
        lock (_systemWriteLock)
        {
            _ = _xamlGuardStore.TryLoad(out _, out var loadStatus);
            if (loadStatus == TaskbarXamlGuardLoadStatus.FutureSchema)
            {
                return new TaskbarXamlResetOutcome(
                    Cleared: false,
                    CurrentExplorerPidExhausted: false,
                    BlockedByFutureSchema: true);
            }

            var wasCorrupt = loadStatus == TaskbarXamlGuardLoadStatus.Corrupt;
            var wasTrippedInMemory = _isXamlTransparentTripped;
            var cleared = _xamlGuardStore.ResetTrippedForKey(fingerprintKey);
            var effectiveCleared = cleared
                || (wasTrippedInMemory && !wasCorrupt && loadStatus != TaskbarXamlGuardLoadStatus.IoError);
            if (effectiveCleared || (!wasCorrupt && loadStatus != TaskbarXamlGuardLoadStatus.IoError))
            {
                _isXamlTransparentTripped = false;
                _trippedFingerprintKey = null;
                _isXamlGuardCorrupt = false;
            }

            // The same plan the next apply will make, so the answer shown after a retry matches it.
            var pidExhausted = false;
            if (effectiveCleared && explorer != 0)
            {
                var explorerAttempted = _attemptedExplorers.Contains((explorer, explorerStart))
                    || (_xamlGuardStore.TryLoad(out var afterState)
                        && TaskbarXamlGuardRules.HasAttemptedExplorer(afterState, explorer, explorerStart));
                pidExhausted = PlanXamlAttach(explorer, explorerAttempted) == TaskbarXamlAttachPlan.Unavailable;
            }
            if (effectiveCleared)
            {
                _retryResetAwaitingApply = true;
            }

            return new TaskbarXamlResetOutcome(
                Cleared: effectiveCleared,
                CurrentExplorerPidExhausted: pidExhausted,
                BlockedByFutureSchema: false);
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
        var explorerPid = ReadTaskbarIdentity().ProcessId;
        var explorerStart = explorerPid != 0 ? (ReadExplorerStartUtcTicks(explorerPid) ?? 0L) : 0L;
        if (explorerPid != 0 && explorerStart != 0)
        {
            lock (XamlFingerprintCacheLock)
            {
                if (CachedShellVersions is { } cached
                    && cached.ExplorerPid == explorerPid
                    && cached.ExplorerStartUtcTicks == explorerStart)
                {
                    return new TaskbarXamlFingerprint(
                        environment.WindowsBuild,
                        environment.WindowsUpdateRevision,
                        cached.ExplorerVersion,
                        cached.TaskbarModuleVersion,
                        ReadXamlDllSha256());
                }
            }
        }

        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var explorerVersion = TryReadFileVersion(Path.Combine(windowsDir, "explorer.exe")) ?? "unknown";
        var taskbarModuleVersion = ReadTaskbarModuleVersion(windowsDir);
        var dllSha256 = ReadXamlDllSha256();
        if (explorerPid != 0 && explorerStart != 0)
        {
            lock (XamlFingerprintCacheLock)
            {
                CachedShellVersions = (explorerPid, explorerStart, explorerVersion, taskbarModuleVersion);
            }
        }

        return new TaskbarXamlFingerprint(
            environment.WindowsBuild,
            environment.WindowsUpdateRevision,
            explorerVersion,
            taskbarModuleVersion,
            dllSha256);
    }

    internal static string ReadTaskbarModuleVersion(string windowsDir)
    {
        var viewVersion = ReadTaskbarViewVersion(windowsDir);
        var taskbarDllVersion = TryReadFileVersion(Path.Combine(windowsDir, "System32", "Taskbar.dll"));
        return (viewVersion, taskbarDllVersion) switch
        {
            ({ Length: > 0 } view, { Length: > 0 } taskbar) => $"{view}+{taskbar}",
            ({ Length: > 0 } view, _) => view,
            (_, { Length: > 0 } taskbar) => taskbar,
            _ => "none"
        };
    }

    private static string? ReadTaskbarViewVersion(string windowsDir)
    {
        try
        {
            var systemAppsDir = Path.Combine(windowsDir, "SystemApps");
            if (Directory.Exists(systemAppsDir))
            {
                foreach (var clientCoreDir in Directory
                             .EnumerateDirectories(systemAppsDir, "MicrosoftWindows.Client.Core_*")
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    var candidate = Path.Combine(clientCoreDir, "Taskbar.View.dll");
                    var version = TryReadFileVersion(candidate);
                    if (!string.IsNullOrEmpty(version))
                    {
                        return version;
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }

        return TryReadFileVersion(Path.Combine(windowsDir, "System32", "Taskbar.View.dll"));
    }

    private static string? TryReadFileVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0 || info.FilePrivatePart > 0)
            {
                return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
            }
            return string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion.Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return null;
        }
    }

    internal static string ReadXamlDllSha256()
    {
        lock (XamlFingerprintCacheLock)
        {
            if (!string.IsNullOrEmpty(CachedXamlDllSha256))
            {
                return CachedXamlDllSha256;
            }
        }

        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "BingLan.Taskbar.Xaml.dll");
            if (!File.Exists(path))
            {
                lock (XamlFingerprintCacheLock)
                {
                    CachedXamlDllSha256 = "missing";
                }
                return "missing";
            }

            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            lock (XamlFingerprintCacheLock)
            {
                CachedXamlDllSha256 = hash;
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
        if (mode is not (TaskbarMode.Transparent or TaskbarMode.Blur))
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

        var environment = mode == TaskbarMode.SystemDefault
            ? _ops.ReadEnvironment(false)
            : await Task.Run(() => _ops.ReadEnvironment(true), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || version != Volatile.Read(ref _requestVersion)) return;

        if (!_startupGuardReconciled && (mode != TaskbarMode.SystemDefault || !_startupPendingChecked))
        {
            await Task.Run(() =>
            {
                lock (_systemWriteLock)
                {
                    EnsureStartupGuardReconciledLocked(environment, requestedMode: mode);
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
            case TaskbarMode.Blur when !TaskbarCompatibility.UsesWin32Taskbar(environment.WindowsBuild):
                await ApplyXamlMaterialAsync(effectiveMode, environment, version, cancellationToken);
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
                SetStatus(TaskbarMode.SystemDefault, compatibility.Reason);
                break;
        }
    }

    private const string BlurUnavailableNotice = "当前任务栏背景不支持模糊，可选择其他外观";

    private async Task ApplyXamlMaterialAsync(
        TaskbarMode mode,
        TaskbarEnvironment environment,
        int version,
        CancellationToken cancellationToken,
        bool retryTemplate = true)
    {
        _requestedXamlMode = mode;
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
                        PidExhaustedFallback: false,
                        Rebind: false);
                }

                var explorerStart = _ops.ReadExplorerStartUtcTicks(explorer) ?? 0L;
                var fingerprintKey = _ops.ReadXamlFingerprint(environment).ToKey();
                _cachedFingerprintKey = fingerprintKey;
                EnsureStartupGuardReconciledLocked(environment, fingerprintKey);

                if (!_xamlGuardStore.TryLoad(out var guardState, out var loadStatus))
                {
                    _isXamlGuardCorrupt = loadStatus == TaskbarXamlGuardLoadStatus.Corrupt;
                    _retryResetAwaitingApply = false;
                    return (
                        Superseded: false,
                        FallbackNotice: (string?)FormatGuardLoadFailureNotice(loadStatus),
                        FingerprintKey: fingerprintKey,
                        ExplorerStartUtcTicks: explorerStart,
                        PidExhaustedFallback: false,
                        Rebind: false);
                }

                _isXamlGuardCorrupt = false;
                if (TaskbarXamlGuardRules.ClearTrippedIfKeyChanged(guardState, fingerprintKey))
                {
                    _ = _xamlGuardStore.TrySave(guardState);
                }

                var isTripped = TaskbarXamlGuardRules.IsTrippedForKey(guardState, fingerprintKey)
                    || (_isXamlTransparentTripped
                        && string.Equals(_trippedFingerprintKey, fingerprintKey, StringComparison.Ordinal));
                _isXamlTransparentTripped = isTripped;
                _trippedFingerprintKey = isTripped ? fingerprintKey : null;
                var explorerAttempted = _attemptedExplorers.Contains((explorer, explorerStart))
                    || TaskbarXamlGuardRules.HasAttemptedExplorer(guardState, explorer, explorerStart);
                var plan = PlanXamlAttach(explorer, explorerAttempted);
                var isPidExhausted = plan == TaskbarXamlAttachPlan.Unavailable;

                var guardedAssessment = TaskbarCompatibility.Assess(
                    mode,
                    environment with
                    {
                        IsXamlKeyTripped = isTripped,
                        IsExplorerPidExhausted = isPidExhausted
                    });
                if (guardedAssessment.SubstituteMode == TaskbarMode.SystemDefault)
                {
                    var pidExhaustedOnly = !isTripped
                        && isPidExhausted
                        && !TaskbarCompatibility.IsKnownBadTransparentVersion(
                            environment.WindowsBuild,
                            environment.WindowsUpdateRevision);
                    var notice = pidExhaustedOnly && _retryResetAwaitingApply
                        ? TaskbarXamlGuardRules.RetryClearedAwaitingExplorerRestartUserMessage
                        : guardedAssessment.Reason;
                    _retryResetAwaitingApply = false;
                    return (
                        Superseded: false,
                        FallbackNotice: (string?)notice,
                        FingerprintKey: fingerprintKey,
                        ExplorerStartUtcTicks: explorerStart,
                        PidExhaustedFallback: pidExhaustedOnly,
                        Rebind: false);
                }

                _retryResetAwaitingApply = false;
                return (
                    Superseded: false,
                    FallbackNotice: (string?)null,
                    FingerprintKey: fingerprintKey,
                    ExplorerStartUtcTicks: explorerStart,
                    PidExhaustedFallback: false,
                    Rebind: plan == TaskbarXamlAttachPlan.Rebind);
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        if (gateCheck.Superseded || _disposed || version != Volatile.Read(ref _requestVersion))
        {
            return;
        }

        if (gateCheck.FallbackNotice is { } blockedNotice)
        {
            SetStatus(TaskbarMode.SystemDefault, blockedNotice);
            if (gateCheck.PidExhaustedFallback
                && ActiveMode == TaskbarMode.SystemDefault
                && !_disposed
                && version == Volatile.Read(ref _requestVersion))
            {
                TrackExhaustedExplorer(explorer, gateCheck.ExplorerStartUtcTicks);
            }
            return;
        }

        var explorerStartUtcTicks = gateCheck.ExplorerStartUtcTicks;
        var fingerprintKey = gateCheck.FingerprintKey;
        // Explorer already holds the component: hand it this session instead of loading again.
        var rebind = gateCheck.Rebind;
        var xamlSession = new TaskbarXamlSession(
            Path.GetDirectoryName(_checkpointPath)!,
            explorer,
            _ops.ReadTaskbarIdentity,
            blur: mode == TaskbarMode.Blur);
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

        // Persist the attempt record atomically BEFORE Explorer is touched, whether by the one
        // InitializeXamlDiagnosticsEx call or by handing a session to the loaded component.
        var preInjection = await Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_disposed || cancellationToken.IsCancellationRequested || version != Volatile.Read(ref _requestVersion))
                {
                    return (Superseded: true, Recorded: false, Notice: string.Empty, PidExhaustedFallback: false);
                }

                if (!rebind && _attemptedExplorers.Contains((explorer, explorerStartUtcTicks)))
                {
                    return (Superseded: false, Recorded: false, Notice: TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage, PidExhaustedFallback: true);
                }

                var pendingAttempt = new TaskbarXamlPendingAttempt(
                    fingerprintKey,
                    explorer,
                    explorerStartUtcTicks,
                    _ops.CurrentHostPid(),
                    _ops.UtcNowTicks());
                TaskbarXamlGuardDecision blocked;
                var recorded = rebind
                    ? _xamlGuardStore.TryRecordPreRebindAttempt(pendingAttempt, out blocked)
                    : _xamlGuardStore.TryRecordPreInjectionAttempt(pendingAttempt, out blocked);
                if (!recorded)
                {
                    _isXamlTransparentTripped = blocked.BlockReason == TaskbarXamlGuardBlockReason.Tripped;
                    if (_isXamlTransparentTripped)
                    {
                        _trippedFingerprintKey = fingerprintKey;
                    }
                    var notice = blocked.UserMessage;
                    if (blocked.BlockReason == TaskbarXamlGuardBlockReason.PersistenceFailed
                        && !_xamlGuardStore.TryLoad(out _, out var failedStatus))
                    {
                        _isXamlGuardCorrupt = failedStatus == TaskbarXamlGuardLoadStatus.Corrupt;
                        notice = FormatGuardLoadFailureNotice(failedStatus);
                    }
                    return (
                        Superseded: false,
                        Recorded: false,
                        Notice: notice,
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
            var restored = await RestoreActiveAsync();
            if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
            SetXamlFallbackStatus(preInjection.Notice, restored);
            if (preInjection.PidExhaustedFallback
                && restored
                && ActiveMode == TaskbarMode.SystemDefault
                && !_disposed
                && version == Volatile.Read(ref _requestVersion))
            {
                TrackExhaustedExplorer(explorer, explorerStartUtcTicks);
            }
            return;
        }

        string? tripReason = null;
        var rebindFailed = false;
        try
        {
            Func<int>? connect = rebind
                ? () => _ops.RebindXamlResident(explorer, xamlSession.MappingName, cancellationToken)
                : _ops.ConnectXamlForTests is { } hook
                    ? () => hook(xamlSession)
                    : null;
            await xamlSession.StartAsync(
                taskbarCount,
                cancellationToken,
                connect,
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
                _ = TripXamlGuardAsync(fingerprintKey, "ExplorerExitedDuringCanceledConnect");
            }
            else
            {
                await WithdrawUnstartedFirstLoadAsync(xamlSession, rebind, explorer, explorerStartUtcTicks);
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
                    _ = TripXamlGuardAsync(fingerprintKey, "ExplorerExitedDuringCanceledConnect");
                }
                else
                {
                    await WithdrawUnstartedFirstLoadAsync(xamlSession, rebind, explorer, explorerStartUtcTicks);
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                return;
            }
            Debug.WriteLine($"XAML 任务栏外观启用失败，恢复系统默认：{exception}");
            if (explorerExited)
            {
                tripReason = "ExplorerExitedDuringConnect";
            }
            else if (mode == TaskbarMode.Blur && xamlSession.NativeError == TaskbarXamlSession.BlurUnavailable)
            {
                var restored = await RestoreActiveAsync();
                if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
                // Explorer may publish the background before its template children.
                // Retry once, only through the already loaded component.
                if (restored && retryTemplate)
                {
                    await Task.Delay(500, cancellationToken);
                    if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
                    var current = await Task.Run(() => _ops.ReadEnvironment(true), cancellationToken);
                    if (_disposed || version != Volatile.Read(ref _requestVersion)) return;
                    var assessment = TaskbarCompatibility.Assess(mode, current);
                    if (!assessment.IsSupported || assessment.SubstituteMode is not null)
                    {
                        SetStatus(TaskbarMode.SystemDefault, assessment.Reason);
                        return;
                    }
                    if (IsSameExplorerAlive(explorer, explorerStartUtcTicks) && _ops.CanRebindXamlResident(explorer))
                    {
                        await ApplyXamlMaterialAsync(mode, current, version, cancellationToken, retryTemplate: false);
                        return;
                    }
                }
                SetXamlFallbackStatus(BlurUnavailableNotice, restored);
                return;
            }
            else if (rebind || xamlSession.TryAbandonLoad())
            {
                // Nothing was loaded and Explorer is still running: this Explorer process
                // keeps its default appearance, and a fresh one gets a first load again.
                // A start that never began loading counts the same.
                rebindFailed = true;
            }
            else
            {
                tripReason = exception.GetType().Name;
            }
        }

        if (rebindFailed)
        {
            var withdrawn = await WithdrawUnstartedFirstLoadAsync(xamlSession, rebind, explorer, explorerStartUtcTicks);
            var restored = await RestoreActiveAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            SetXamlFallbackStatus(withdrawn
                ? TaskbarXamlGuardRules.LoadNotStartedUserMessage
                : TaskbarXamlGuardRules.ExplorerPidExhaustedUserMessage, restored);
            if (!withdrawn && restored && ActiveMode == TaskbarMode.SystemDefault && !_disposed && version == Volatile.Read(ref _requestVersion))
            {
                TrackExhaustedExplorer(explorer, explorerStartUtcTicks);
            }
            return;
        }

        if (tripReason is not null)
        {
            await TripXamlGuardAsync(fingerprintKey, tripReason);
            var restored = await RestoreActiveAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || version != Volatile.Read(ref _requestVersion))
            {
                return;
            }
            SetXamlFallbackStatus(TaskbarXamlGuardRules.TrippedUserMessage, restored);
            return;
        }

        EnsureMessageWindow();
        _explorerProcessId = explorer;
        _explorerStartUtcTicks = explorerStartUtcTicks;
        _keepAliveTimer.Start();
        SetStatus(mode, string.Empty);
    }

    private void SetXamlFallbackStatus(string notice, bool restored) =>
        SetStatus(TaskbarMode.SystemDefault, restored
            ? notice
            : "任务栏外观未能启用，恢复尚未确认；下次启动时会再次恢复");

    private void TrackExhaustedExplorer(uint explorer, long explorerStartUtcTicks)
    {
        _pidExhaustedExplorer = (explorer, explorerStartUtcTicks);
        EnsureMessageWindow();
        _keepAliveTimer.Start();
    }

    /// <summary>
    /// Decides how to reach the component of this Explorer process. A component found without
    /// a usable rendezvous is looked at once more: another host's load may have finished
    /// settling in between the two looks.
    /// </summary>
    private TaskbarXamlAttachPlan PlanXamlAttach(uint explorer, bool explorerAttempted)
    {
        var residentAvailable = _ops.CanRebindXamlResident(explorer);
        var componentLoaded = !residentAvailable && !explorerAttempted && _ops.IsXamlComponentLoaded(explorer);
        if (componentLoaded)
        {
            residentAvailable = _ops.CanRebindXamlResident(explorer);
        }

        return TaskbarXamlResidentRules.PlanAttach(residentAvailable, explorerAttempted, componentLoaded);
    }

    /// <summary>
    /// A first load that was put on record but never reached Explorer leaves that process
    /// untouched. The record is withdrawn so the process can still be loaded later; it stays
    /// when a component is found there after all.
    /// </summary>
    private Task<bool> WithdrawUnstartedFirstLoadAsync(
        TaskbarXamlSession session,
        bool rebind,
        uint explorer,
        long explorerStartUtcTicks)
    {
        // Giving the load up first settles it: it is not called after the record is gone.
        if (rebind || !session.TryAbandonLoad())
        {
            return Task.FromResult(false);
        }

        return Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (_ops.IsXamlComponentLoaded(explorer))
                {
                    return false;
                }

                // The record on disk decides: while it stands, this Explorer stays unavailable.
                if (!_xamlGuardStore.ReleaseAttemptedExplorer(explorer, explorerStartUtcTicks))
                {
                    return false;
                }

                _attemptedExplorers.Remove((explorer, explorerStartUtcTicks));
                return true;
            }
        });
    }

    private void EnsureStartupGuardReconciledLocked(
        TaskbarEnvironment environment,
        string? fingerprintKey = null,
        TaskbarMode requestedMode = TaskbarMode.Transparent)
    {
        if (_startupGuardReconciled)
        {
            return;
        }

        if (fingerprintKey is null && requestedMode is not (TaskbarMode.Transparent or TaskbarMode.Blur))
        {
            if (!_xamlGuardStore.TryLoad(out var loadedState, out var loadStatus))
            {
                _isXamlGuardCorrupt = loadStatus == TaskbarXamlGuardLoadStatus.Corrupt;
                return;
            }

            if (!TaskbarXamlGuardRules.ShouldComputeFingerprintOnStartup(requestedMode, loadedState))
            {
                _startupPendingChecked = true;
                _isXamlGuardCorrupt = false;
                foreach (var attempted in loadedState.AttemptedExplorers)
                {
                    _attemptedExplorers.Add((attempted.ExplorerPid, attempted.ExplorerStartUtcTicks));
                }
                if (string.IsNullOrEmpty(loadedState.TrippedFingerprintKey))
                {
                    _isXamlTransparentTripped = false;
                    _trippedFingerprintKey = null;
                    _startupGuardReconciled = true;
                }
                return;
            }
        }

        var key = fingerprintKey ?? _ops.ReadXamlFingerprint(environment).ToKey();
        _cachedFingerprintKey = key;
        if (!_xamlGuardStore.TryReconcileStartup(
                _ops.CurrentHostPid(),
                IsSameExplorerAlive,
                _ops.UtcNowTicks(),
                out var state,
                key))
        {
            if (!_xamlGuardStore.TryLoad(out _, out var failedStatus))
            {
                _isXamlGuardCorrupt = failedStatus == TaskbarXamlGuardLoadStatus.Corrupt;
            }
            return;
        }

        _startupPendingChecked = true;
        _startupGuardReconciled = true;
        _isXamlGuardCorrupt = false;
        foreach (var attempted in state.AttemptedExplorers)
        {
            _attemptedExplorers.Add((attempted.ExplorerPid, attempted.ExplorerStartUtcTicks));
        }
        _isXamlTransparentTripped = TaskbarXamlGuardRules.IsTrippedForKey(state, key);
        _trippedFingerprintKey = _isXamlTransparentTripped ? key : null;
    }

    private static string FormatGuardLoadFailureNotice(TaskbarXamlGuardLoadStatus status) => status switch
    {
        TaskbarXamlGuardLoadStatus.Corrupt => TaskbarXamlGuardRules.CorruptGuardFileUserMessage,
        TaskbarXamlGuardLoadStatus.FutureSchema => TaskbarXamlGuardRules.FutureSchemaGuardFileUserMessage,
        _ => TaskbarXamlGuardRules.PersistenceFailedUserMessage
    };

    private bool IsSameExplorerAlive(uint explorerPid, long expectedStartUtcTicks)
    {
        if (explorerPid == 0)
        {
            return false;
        }

        var currentPid = _ops.ReadTaskbarIdentity().ProcessId;
        var isRunning = _ops.IsProcessRunning(explorerPid);
        var actualStart = isRunning && currentPid == explorerPid && expectedStartUtcTicks > 0
            ? _ops.ReadExplorerStartUtcTicks(explorerPid)
            : null;
        return TaskbarXamlGuardRules.IsSameExplorerAlive(
            explorerPid,
            expectedStartUtcTicks,
            isRunning,
            currentPid,
            actualStart);
    }

    private Task TripXamlGuardAsync(string fingerprintKey, string reason)
    {
        _pendingXamlAttempt = null;
        Interlocked.Exchange(ref _confirmingXamlAttempt, null);
        _trippedFingerprintKey = fingerprintKey;
        _isXamlTransparentTripped = true;
        var resetVersion = Volatile.Read(ref _guardResetVersion);
        var nowTicks = _ops.UtcNowTicks();
        var writeTask = Task.Run(() =>
        {
            lock (_systemWriteLock)
            {
                if (resetVersion != Volatile.Read(ref _guardResetVersion))
                {
                    return;
                }
                _xamlGuardStore.Trip(fingerprintKey, reason, nowTicks);
            }
        });
        _inFlightGuardWrite = writeTask;
        return writeTask;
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
            // Include the native XAML session's four-second restore window. If Explorer
            // still holds a write, leave the checkpoint for startup recovery.
            if (!RestoreActiveAsync().Wait(TimeSpan.FromSeconds(5)))
                Debug.WriteLine("退出时任务栏恢复仍在等待资源管理器。");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"任务栏恢复失败：{exception}");
        }
        try
        {
            _inFlightGuardWrite?.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"等待任务栏熔断落盘失败：{exception}");
        }
        _messageWindow?.Dispose();
        _messageWindow = null;
    }

    private bool HoldsAccent => _heldAccent != TaskbarNativeMethods.AccentDisabled;

    // Holds transparent and blur window accents on the Windows 10 taskbar.
    // The checkpoint's TransparencyApplied restores both by disabling the accent.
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
            // Subscribe explicitly for Modern Standby. A failed registration leaves
            // the top-level window listening for ordinary resume broadcasts.
            if (_resumeNotification == 0 && _messageWindow is { } window)
            {
                _resumeNotification = TaskbarNativeMethods.RegisterSuspendResumeNotification(
                    window.Handle, TaskbarNativeMethods.DeviceNotifyWindowHandle);
            }
            _keepAliveTimer.Start();
            SetStatus(TaskbarMode.SmartHide, string.Empty);
            return;
        }

        SetStatus(TaskbarMode.SystemDefault, "Windows 没有接受任务栏自动隐藏设置");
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
                _ops.RunStoredAutoHideCleanup();
                if (pending is not null && ReferenceEquals(_pendingXamlAttempt, pending))
                {
                    var explorerAlive = IsSameExplorerAlive(pending.ExplorerPid, pending.ExplorerStartUtcTicks);
                    // A timeout leaves the lease unconfirmed. Keep the attempt until
                    // a later restore succeeds or the recorded Explorer exits.
                    if (restored || !explorerAlive)
                    {
                        _pendingXamlAttempt = null;
                        Interlocked.CompareExchange(ref _confirmingXamlAttempt, null, pending);
                        if (_xamlGuardStore.CancelPendingOnCleanStop(pending, explorerAlive, _ops.UtcNowTicks(), out var tripped)
                            && tripped)
                        {
                            _trippedFingerprintKey = pending.FingerprintKey;
                            _isXamlTransparentTripped = true;
                        }
                    }
                }
                if (!restored)
                {
                    var key = _cachedFingerprintKey ?? _ops.ReadXamlFingerprint(_ops.ReadEnvironment(false)).ToKey();
                    if (_xamlGuardStore.TryLoad(out var guardState)
                        && TaskbarXamlGuardRules.IsTrippedForKey(guardState, key))
                    {
                        _pendingXamlAttempt = null;
                        _trippedFingerprintKey = key;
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
        var plan = TaskbarRecovery.Plan(checkpoint, ops.GetAutoHide(), ops.IsAutoHideStored());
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
            // The taskbar is shown again. A flag still stored for the next sign-in would bring
            // auto-hide back; when it could not be cleared, a marker has it cleared on a later
            // start or mode change, without holding the restore (and every other mode) back.
            if (!autoHide && ops.IsAutoHideStored())
            {
                ops.MarkStoredAutoHideCleanup();
            }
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
        if (_resumeNotification != 0)
        {
            TaskbarNativeMethods.UnregisterSuspendResumeNotification(_resumeNotification);
            _resumeNotification = 0;
        }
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

        if (_xamlSession is not null && ActiveMode is (TaskbarMode.Transparent or TaskbarMode.Blur))
        {
            var environment = _ops.ReadEnvironment(false);
            if (!environment.IsSystemTransparencyEnabled)
            {
                // The user turned the transparency effects off while we held the mode.
                // Step aside; the restore leaves the off value alone and only clears
                // what the app itself switched on.
                _ = RestoreRuntimeAsync(
                    "Windows 透明效果已被关闭，已恢复系统默认；重新选择外观会自动重新开启",
                    "Windows 透明效果已被关闭，已停止调整；下次启动时会核对恢复状态");
                return;
            }

            var compatibility = TaskbarCompatibility.Assess(_requestedXamlMode, environment);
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
            if (_xamlSession?.NativeError is int error && error != 0)
            {
                if (ActiveMode == TaskbarMode.Blur && error == TaskbarXamlSession.BlurUnavailable)
                {
                    _inFlightXamlFallback = RestoreRuntimeAsync(BlurUnavailableNotice, "任务栏背景已更改，等待恢复确认");
                    return;
                }
                var key = _pendingXamlAttempt?.FingerprintKey ?? _cachedFingerprintKey;
                if (!string.IsNullOrEmpty(key))
                {
                    TripAndFallbackToDefault(key, "XamlNativeError");
                }
                else
                {
                    TripAndFallbackToDefaultWithEnvironment(environment, "XamlNativeError");
                }
                return;
            }
            if (_xamlSession?.IsActive != true && _breaker.RecordFailure())
            {
                if (_pendingXamlAttempt is { } pending)
                {
                    TripAndFallbackToDefault(pending.FingerprintKey, "XamlSessionInactiveDuringStabilityWindow");
                    return;
                }
                StopReapplying();
                _ = RestoreRuntimeAsync("任务栏背景不可用，已恢复系统默认",
                    "任务栏背景不可用，已停止调整；下次启动时会核对恢复状态");
            }
            else if (_xamlSession?.IsActive == true) _breaker.RecordSuccess();
            return;
        }

        if (TryRetryXamlAfterPidExhaustedExplorerRestart())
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
            _ = RestoreRuntimeAsync("任务栏适配出错，已恢复系统默认", "任务栏适配出错，下次启动时恢复");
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
        // Every sleep/hibernate resume sends the automatic event. ResumeSuspend can
        // arrive later when the user returns, so it must not restart this recovery.
        var resumed = message == TaskbarNativeMethods.WmPowerBroadcast
            && wParam == TaskbarNativeMethods.PbtApmResumeAutomatic;
        if (!_disposed && resumed && ActiveMode == TaskbarMode.SmartHide && _ownsAutoHide)
        {
            _autoHideRecoveryAttempts = AutoHideRecoveryAttemptCount;
            _reapplyTimer.Start();
        }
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
        if (_xamlSession is not null && ActiveMode is (TaskbarMode.Transparent or TaskbarMode.Blur) && taskbarCreated)
        {
            var current = _ops.ReadTaskbarIdentity();
            if (!HandlePendingXamlStability(current))
            {
                TryReconnectXaml(current.ProcessId);
            }
        }
        else if (taskbarCreated && TryRetryXamlAfterPidExhaustedExplorerRestart())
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
            ? _ops.ReadExplorerStartUtcTicks(currentIdentity.ProcessId)
            : null;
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
            TripAndFallbackToDefault(pending.FingerprintKey, "ExplorerExitedWithinStabilityWindow");
            return true;
        }

        if (outcome == TaskbarXamlStabilityOutcome.ConfirmedStable)
        {
            if (ReferenceEquals(_pendingXamlAttempt, pending)
                && Interlocked.CompareExchange(ref _confirmingXamlAttempt, pending, null) is null)
            {
                _ = Task.Run(() =>
                {
                    lock (_systemWriteLock)
                    {
                        try
                        {
                            // Forget the attempt only once the guard file says so; a failed
                            // write keeps it here, so the next check (or the clean stop on
                            // exit) writes again instead of leaving a stale attempt on disk.
                            if (ReferenceEquals(_pendingXamlAttempt, pending)
                                && _xamlGuardStore.ConfirmStability(pending))
                            {
                                _pendingXamlAttempt = null;
                            }
                        }
                        finally
                        {
                            Interlocked.CompareExchange(ref _confirmingXamlAttempt, null, pending);
                        }
                    }
                });
            }
        }

        return false;
    }

    private void TripAndFallbackToDefault(string fingerprintKey, string reason)
    {
        StopReapplying();
        var tripTask = TripXamlGuardAsync(fingerprintKey, reason);
        _inFlightXamlFallback = FallbackAfterTripAsync(tripTask);
    }

    private void TripAndFallbackToDefaultWithEnvironment(TaskbarEnvironment environment, string reason)
    {
        StopReapplying();
        _pendingXamlAttempt = null;
        Interlocked.Exchange(ref _confirmingXamlAttempt, null);
        _isXamlTransparentTripped = true;
        var resetVersion = Volatile.Read(ref _guardResetVersion);
        var nowTicks = _ops.UtcNowTicks();
        var tripTask = Task.Run(() =>
        {
            var key = _ops.ReadXamlFingerprint(environment).ToKey();
            _cachedFingerprintKey = key;
            lock (_systemWriteLock)
            {
                if (resetVersion != Volatile.Read(ref _guardResetVersion))
                {
                    return;
                }
                _trippedFingerprintKey = key;
                _xamlGuardStore.Trip(key, reason, nowTicks);
            }
        });
        _inFlightGuardWrite = tripTask;
        _inFlightXamlFallback = FallbackAfterTripAsync(tripTask);
    }

    private async Task FallbackAfterTripAsync(Task tripTask)
    {
        var version = Volatile.Read(ref _requestVersion);
        var mode = _requestedXamlMode;
        try
        {
            await tripTask;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"写入任务栏熔断记录异常：{exception}");
        }
        if (!_disposed && version == Volatile.Read(ref _requestVersion))
        {
            await ApplyAsync(mode, forceReapply: true);
        }
    }

    private bool TryReconnectXaml(uint explorer)
    {
        if (explorer == 0 || explorer == _explorerProcessId) return false;
        _explorerProcessId = explorer;
        _explorerStartUtcTicks = _ops.ReadExplorerStartUtcTicks(explorer) ?? 0L;
        _ = ApplyAsync(_requestedXamlMode, forceReapply: true);
        return true;
    }

    private bool TryRetryXamlAfterPidExhaustedExplorerRestart()
    {
        if (_pidExhaustedExplorer is not { } exhausted || _isXamlTransparentTripped || ActiveMode != TaskbarMode.SystemDefault)
        {
            return false;
        }

        var current = _ops.ReadTaskbarIdentity();
        if (current.ProcessId == 0)
        {
            return false;
        }

        var currentStart = _ops.ReadExplorerStartUtcTicks(current.ProcessId);
        if (current.ProcessId == exhausted.Pid
            && (currentStart is null || currentStart.Value == exhausted.StartUtcTicks))
        {
            return false;
        }

        _pidExhaustedExplorer = null;
        _inFlightXamlFallback = ApplyAsync(_requestedXamlMode, forceReapply: true);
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
            // A resume broadcast can arrive while the pre-sleep Shell query is in flight.
            || _autoHideRecoveryAttempts > 0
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

    internal Task WaitForPendingGuardWriteForTests() => _inFlightGuardWrite ?? Task.CompletedTask;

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
                ? "未能恢复任务栏自动隐藏，已恢复系统默认"
                : "未能恢复任务栏自动隐藏，下次启动时会再次核对");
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
        return window != 0 && NativeMethods.GetWindowThreadProcessId(window, out var processId) != 0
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
    /// <summary>Per user, like the flag it stands for: the preview and the installed app share it.</summary>
    internal static string StoredAutoHideMarkerPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BingLanWidgets",
        TaskbarStoredAutoHideCleanup.MarkerFileName);

    internal static StoredAutoHideProbe LiveStoredAutoHideProbe { get; } = new(
        HasTaskbarWindow,
        GetAutoHide,
        () => IsAutoHideStored() == true,
        TryClearStoredAutoHideBit);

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

    private static readonly Core.Dock.AppBarCallGate AutoHideQuery = new();
    private static volatile bool _lastKnownAutoHide;

    /// <summary>Bound read-only UI probes separately from the adapter's recovery transactions.</summary>
    internal static bool IsWindowsAutoHideOn()
    {
        if (AutoHideQuery.TryInvoke(GetAutoHide, TimeSpan.FromMilliseconds(40), out var enabled))
            _lastKnownAutoHide = enabled;
        return _lastKnownAutoHide;
    }

    // The first probe after a settings change or restore can time out during shell relayout.
    internal static void ConfirmAutoHideChange(bool enabled)
    {
        _lastKnownAutoHide = enabled;
        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts(clearAutoHideEdges: !enabled);
    }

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
        if (matched) ConfirmAutoHideChange(autoHide);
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

    private const long ExplorerProcessMs = 5_000;
    private static (uint ProcessId, long ReadAt) _explorerProcess;
    private static readonly Lock ExplorerProcessGate = new();

    // The edge strips ask several times a second; a process name is looked up once per interval.
    private static bool IsExplorerWindow(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        lock (ExplorerProcessGate)
        {
            if (processId != 0 && processId == _explorerProcess.ProcessId
                && Environment.TickCount64 - _explorerProcess.ReadAt < ExplorerProcessMs)
            {
                return true;
            }
        }
        try
        {
            using var process = Process.GetProcessById((int)processId);
            var isExplorer = process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
            if (isExplorer)
            {
                lock (ExplorerProcessGate)
                {
                    _explorerProcess = (processId, Environment.TickCount64);
                }
            }
            return isExplorer;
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

internal readonly record struct TaskbarXamlResetOutcome(
    bool Cleared,
    bool CurrentExplorerPidExhausted,
    bool BlockedByFutureSchema);

internal sealed class TaskbarPlatformOps
{
    internal delegate bool SetAccentDelegate(IReadOnlyList<nint> taskbars, int accentState, out string error);

    internal static TaskbarPlatformOps Live { get; } = new();

    internal Func<bool> GetAutoHide { get; init; } = TaskbarAdapter.GetAutoHide;
    internal Func<bool, bool> SetAutoHide { get; init; } = TaskbarAdapter.SetAutoHide;
    internal Func<bool> IsAutoHideStored { get; init; } = () => TaskbarAdapter.IsAutoHideStored() == true;
    internal Action MarkStoredAutoHideCleanup { get; init; } =
        () => TaskbarStoredAutoHideCleanup.MarkPending(TaskbarAdapter.StoredAutoHideMarkerPath);
    internal Action RunStoredAutoHideCleanup { get; init; } =
        () => TaskbarStoredAutoHideCleanup.TryRunPending(TaskbarAdapter.StoredAutoHideMarkerPath, TaskbarAdapter.LiveStoredAutoHideProbe);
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
    internal Func<uint, bool> CanRebindXamlResident { get; init; } = TaskbarXamlResident.CanRebind;
    internal Func<uint, bool> IsXamlComponentLoaded { get; init; } = TaskbarXamlResident.IsComponentLoaded;
    internal Func<uint, string, CancellationToken, int> RebindXamlResident { get; init; } = TaskbarXamlResident.Rebind;
    internal Func<TaskbarXamlSession, int>? ConnectXamlForTests { get; init; }
    internal TimeSpan? XamlTargetWaitTimeoutForTests { get; init; }
}

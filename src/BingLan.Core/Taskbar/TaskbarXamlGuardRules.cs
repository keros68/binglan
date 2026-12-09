using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BingLan.Core.Taskbar;

/// <summary>
/// Composite identity for the Windows shell taskbar XAML surface and BingLan's native
/// adapter DLL. Changing any field produces a different key so an update to Windows,
/// Explorer, taskbar modules, or BingLan automatically clears a previous trip.
/// </summary>
public sealed record TaskbarXamlFingerprint(
    int WindowsBuild,
    int? WindowsUpdateRevision,
    string ExplorerFileVersion,
    string TaskbarModuleVersion,
    string DllSha256)
{
    public string ToKey() =>
        $"build={WindowsBuild}"
        + $"|ubr={(WindowsUpdateRevision?.ToString(CultureInfo.InvariantCulture) ?? "unknown")}"
        + $"|explorer={Normalize(ExplorerFileVersion, "unknown")}"
        + $"|taskbar={Normalize(TaskbarModuleVersion, "none")}"
        + $"|dll={Normalize(DllSha256, "unknown").ToUpperInvariant()}";

    private static string Normalize(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value.Trim().Replace('|', '_').Replace('\r', '_').Replace('\n', '_');
    }
}

public sealed record TaskbarXamlPendingAttempt(
    string FingerprintKey,
    uint ExplorerPid,
    long ExplorerStartUtcTicks,
    int HostPid,
    long StartedAtUtcTicks);

public sealed record TaskbarXamlExplorerAttempt(
    uint ExplorerPid,
    long ExplorerStartUtcTicks);

public enum TaskbarXamlGuardBlockReason
{
    None,
    Tripped,
    ExplorerPidExhausted,
    PersistenceFailed
}

public sealed record TaskbarXamlGuardDecision(
    bool Allowed,
    TaskbarXamlGuardBlockReason BlockReason,
    string UserMessage);

public enum TaskbarXamlStabilityOutcome
{
    Pending,
    ConfirmedStable,
    ExplorerExited
}

public enum TaskbarXamlGuardLoadStatus
{
    Missing,
    Valid,
    Corrupt,
    FutureSchema,
    IoError
}

/// <summary>
/// Runtime-only persistent circuit breaker state stored in <c>taskbar-xaml-guard.json</c>
/// next to <c>taskbar-recovery.json</c>. Owned by the local machine runtime cache and
/// never exported in theme packs.
/// </summary>
public sealed class TaskbarXamlGuardState
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TaskbarXamlPendingAttempt? PendingAttempt { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrippedFingerprintKey { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrippedReason { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TrippedAtUtcTicks { get; set; }

    public List<TaskbarXamlExplorerAttempt> AttemptedExplorers { get; set; } = [];

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    public static TaskbarXamlGuardState? Parse(string json) =>
        TryParse(json, out var state, out _) ? state : null;

    public static bool TryParse(
        string json,
        out TaskbarXamlGuardState? state,
        out TaskbarXamlGuardLoadStatus status)
    {
        state = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                status = TaskbarXamlGuardLoadStatus.Corrupt;
                return false;
            }

            if (!document.RootElement.TryGetProperty("SchemaVersion", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var schemaVersion))
            {
                status = TaskbarXamlGuardLoadStatus.Corrupt;
                return false;
            }

            if (schemaVersion > CurrentSchemaVersion)
            {
                status = TaskbarXamlGuardLoadStatus.FutureSchema;
                return false;
            }

            if (schemaVersion < 1)
            {
                status = TaskbarXamlGuardLoadStatus.Corrupt;
                return false;
            }

            var parsed = JsonSerializer.Deserialize<TaskbarXamlGuardState>(json, JsonOptions);
            if (parsed is null || parsed.SchemaVersion < 1)
            {
                status = TaskbarXamlGuardLoadStatus.Corrupt;
                return false;
            }

            if (parsed.SchemaVersion > CurrentSchemaVersion)
            {
                status = TaskbarXamlGuardLoadStatus.FutureSchema;
                return false;
            }

            parsed.AttemptedExplorers ??= [];
            state = parsed;
            status = TaskbarXamlGuardLoadStatus.Valid;
            return true;
        }
        catch (JsonException)
        {
            status = TaskbarXamlGuardLoadStatus.Corrupt;
            return false;
        }
    }
}

public static class TaskbarXamlGuardRules
{
    public const string FileName = "taskbar-xaml-guard.json";
    public const int MaxTrackedExplorerAttempts = 8;

    public static readonly TimeSpan StabilityWindow = TimeSpan.FromSeconds(15);

    public const string TrippedUserMessage =
        "此 Windows 环境的任务栏透明已触发保护并回退模糊；可点下方“重试透明”清除记录（若资源管理器未重启，将在重启资源管理器或重新登录后生效）";

    public const string ExplorerPidExhaustedUserMessage =
        "当前资源管理器会话无法重新连接任务栏透明组件，暂用模糊；重启资源管理器或重新登录后可再次启用透明";

    public const string RetryClearedAwaitingExplorerRestartUserMessage =
        "已清除保护记录，但当前资源管理器会话无法重新连接任务栏透明组件，暂保持模糊；重启资源管理器或重新登录后将自动恢复透明";

    public const string LoadNotStartedUserMessage =
        "任务栏透明这次没有启用，暂用模糊；可重新选择透明再试";

    public const string PersistenceFailedUserMessage =
        "无法写入任务栏透明保护记录，暂用模糊以保证稳定";

    public const string CorruptGuardFileUserMessage =
        "任务栏透明保护记录已损坏，暂用模糊；可点下方“重试透明”备份损坏文件并重建记录";

    public const string FutureSchemaGuardFileUserMessage =
        "任务栏透明保护记录来自更新版本的冰蓝桌面，未覆盖并暂用模糊；请更新应用后再启用透明";

    public static bool IsTrippedForKey(TaskbarXamlGuardState state, string currentFingerprintKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        return !string.IsNullOrEmpty(currentFingerprintKey)
            && string.Equals(state.TrippedFingerprintKey, currentFingerprintKey, StringComparison.Ordinal);
    }

    /// <summary>
    /// Clears a previously tripped key once the composite fingerprint key has changed
    /// (Windows update, Explorer/taskbar module update, or BingLan native DLL update).
    /// </summary>
    public static bool ClearTrippedIfKeyChanged(TaskbarXamlGuardState state, string currentFingerprintKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrEmpty(state.TrippedFingerprintKey)
            || string.IsNullOrEmpty(currentFingerprintKey)
            || string.Equals(state.TrippedFingerprintKey, currentFingerprintKey, StringComparison.Ordinal))
        {
            return false;
        }

        state.TrippedFingerprintKey = null;
        state.TrippedReason = null;
        state.TrippedAtUtcTicks = null;
        return true;
    }

    public static bool HasAttemptedExplorer(
        TaskbarXamlGuardState state,
        uint explorerPid,
        long explorerStartUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (explorerPid == 0)
        {
            return false;
        }

        return state.AttemptedExplorers.Any(entry =>
            entry.ExplorerPid == explorerPid && entry.ExplorerStartUtcTicks == explorerStartUtcTicks);
    }

    public static void RecordAttemptedExplorer(
        TaskbarXamlGuardState state,
        uint explorerPid,
        long explorerStartUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (explorerPid == 0)
        {
            return;
        }

        if (HasAttemptedExplorer(state, explorerPid, explorerStartUtcTicks))
        {
            return;
        }

        state.AttemptedExplorers.Add(new TaskbarXamlExplorerAttempt(explorerPid, explorerStartUtcTicks));
        while (state.AttemptedExplorers.Count > MaxTrackedExplorerAttempts)
        {
            state.AttemptedExplorers.RemoveAt(0);
        }
    }

    public static TaskbarXamlGuardDecision Evaluate(
        TaskbarXamlGuardState state,
        string currentFingerprintKey,
        uint explorerPid,
        long explorerStartUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsTrippedForKey(state, currentFingerprintKey))
        {
            return new TaskbarXamlGuardDecision(false, TaskbarXamlGuardBlockReason.Tripped, TrippedUserMessage);
        }

        if (HasAttemptedExplorer(state, explorerPid, explorerStartUtcTicks))
        {
            return new TaskbarXamlGuardDecision(
                false,
                TaskbarXamlGuardBlockReason.ExplorerPidExhausted,
                ExplorerPidExhaustedUserMessage);
        }

        return new TaskbarXamlGuardDecision(true, TaskbarXamlGuardBlockReason.None, string.Empty);
    }

    /// <summary>
    /// Determines whether startup guard reconciliation needs the full SHA-256 fingerprint.
    /// A residual <see cref="TaskbarXamlGuardState.PendingAttempt"/> MUST always compute
    /// the fingerprint and reconcile; skipping is only allowed when no pending attempt
    /// exists and the requested mode is not Transparent.
    /// </summary>
    public static bool ShouldComputeFingerprintOnStartup(
        Models.TaskbarMode requestedMode,
        TaskbarXamlGuardState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return requestedMode == Models.TaskbarMode.Transparent || state.PendingAttempt is not null;
    }

    /// <summary>
    /// Reconciles an unconfirmed <see cref="TaskbarXamlGuardState.PendingAttempt"/> found on
    /// startup before this host has initiated any XAML attachment of its own. Any orphaned
    /// pending attempt means either Explorer exited or the previous BingLan host crashed /
    /// terminated uncleanly during the stability window, so its key is tripped immediately.
    /// </summary>
    public static bool ReconcileOnStartup(
        TaskbarXamlGuardState state,
        int currentHostPid,
        Func<uint, long, bool> isSameExplorerRunning,
        long nowUtcTicks,
        string? currentFingerprintKey = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(isSameExplorerRunning);

        var changed = false;
        if (state.PendingAttempt is { } pending)
        {
            var explorerStillRunning = pending.ExplorerPid != 0
                && isSameExplorerRunning(pending.ExplorerPid, pending.ExplorerStartUtcTicks);
            var reason = !explorerStillRunning
                ? "ExplorerExitedDuringPendingAttempt"
                : pending.HostPid != currentHostPid
                    ? "HostUncleanExitDuringStabilityWindow"
                    : "UnconfirmedPendingAttemptOnStartup";

            TripKey(state, pending.FingerprintKey, reason, nowUtcTicks);
            changed = true;
        }

        if (!string.IsNullOrEmpty(currentFingerprintKey)
            && ClearTrippedIfKeyChanged(state, currentFingerprintKey))
        {
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Determines whether the recorded Explorer process is still the live taskbar owner.
    /// A transient <c>null</c> start-time read (e.g. handle/ACL hiccup) for a live process that
    /// still owns <c>Shell_TrayWnd</c> is treated as alive/unknown start-time rather than exited.
    /// </summary>
    public static bool IsSameExplorerAlive(
        uint expectedExplorerPid,
        long expectedStartUtcTicks,
        bool isProcessRunning,
        uint currentTaskbarExplorerPid,
        long? actualStartUtcTicks)
    {
        if (expectedExplorerPid == 0
            || !isProcessRunning
            || currentTaskbarExplorerPid != expectedExplorerPid)
        {
            return false;
        }

        if (actualStartUtcTicks is { } live
            && expectedStartUtcTicks > 0
            && live != expectedStartUtcTicks)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Evaluates whether an active post-injection attempt has survived the 15-second stability
    /// window, is still pending, or failed because the targeted Explorer process exited or
    /// changed PID / start time.
    /// </summary>
    public static TaskbarXamlStabilityOutcome EvaluateLiveStability(
        TaskbarXamlPendingAttempt pending,
        uint currentExplorerPid,
        long? currentExplorerStartUtcTicks,
        bool recordedExplorerStillRunning,
        bool sessionActive,
        long nowUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(pending);

        if (!recordedExplorerStillRunning
            || currentExplorerPid != pending.ExplorerPid
            || (currentExplorerStartUtcTicks is { } liveStart
                && pending.ExplorerStartUtcTicks > 0
                && liveStart != pending.ExplorerStartUtcTicks))
        {
            return TaskbarXamlStabilityOutcome.ExplorerExited;
        }

        var elapsedTicks = nowUtcTicks > pending.StartedAtUtcTicks
            ? nowUtcTicks - pending.StartedAtUtcTicks
            : 0L;
        var startTimeConfirmed = pending.ExplorerStartUtcTicks <= 0
            || (currentExplorerStartUtcTicks is { } confirmedStart
                && confirmedStart == pending.ExplorerStartUtcTicks);
        if (elapsedTicks >= StabilityWindow.Ticks
            && sessionActive
            && currentExplorerPid == pending.ExplorerPid
            && startTimeConfirmed)
        {
            return TaskbarXamlStabilityOutcome.ConfirmedStable;
        }

        return TaskbarXamlStabilityOutcome.Pending;
    }

    public static void TripKey(TaskbarXamlGuardState state, string fingerprintKey, string reason, long nowUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.TrippedFingerprintKey = fingerprintKey;
        state.TrippedReason = reason;
        state.TrippedAtUtcTicks = nowUtcTicks;
        state.PendingAttempt = null;
    }

    public static bool ResetTrippedKey(TaskbarXamlGuardState state, string currentFingerprintKey)
    {
        ArgumentNullException.ThrowIfNull(state);
        var changed = false;
        if (!string.IsNullOrEmpty(state.TrippedFingerprintKey)
            && (string.IsNullOrEmpty(currentFingerprintKey)
                || string.Equals(state.TrippedFingerprintKey, currentFingerprintKey, StringComparison.Ordinal)))
        {
            state.TrippedFingerprintKey = null;
            state.TrippedReason = null;
            state.TrippedAtUtcTicks = null;
            changed = true;
        }

        if (state.PendingAttempt is { } pending
            && (string.IsNullOrEmpty(currentFingerprintKey)
                || string.Equals(pending.FingerprintKey, currentFingerprintKey, StringComparison.Ordinal)))
        {
            state.PendingAttempt = null;
            changed = true;
        }

        return changed;
    }
}

/// <summary>
/// Atomic JSON persistence store for <c>taskbar-xaml-guard.json</c>.
/// Writes go to a temporary file flushed to disk before replacing the target file.
/// </summary>
public sealed class TaskbarXamlGuardStore
{
    private readonly string _path;
    private readonly object _sync = new();

    public TaskbarXamlGuardStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Guard store path cannot be empty.", nameof(path));
        }

        _path = path;
    }

    public string FilePath => _path;

    public static string PathForDataDirectory(string dataDirectory) =>
        Path.Combine(dataDirectory, TaskbarXamlGuardRules.FileName);

    public TaskbarXamlGuardState Load()
    {
        lock (_sync)
        {
            TryLoadUnsafe(out var state, out _);
            return state;
        }
    }

    public bool TryLoad(out TaskbarXamlGuardState state)
    {
        lock (_sync)
        {
            return TryLoadUnsafe(out state, out _);
        }
    }

    public bool TryLoad(out TaskbarXamlGuardState state, out TaskbarXamlGuardLoadStatus status)
    {
        lock (_sync)
        {
            return TryLoadUnsafe(out state, out status);
        }
    }

    public bool TrySave(TaskbarXamlGuardState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_sync)
        {
            if (state.SchemaVersion is < 1 or > TaskbarXamlGuardState.CurrentSchemaVersion)
            {
                return false;
            }

            if (!TryLoadUnsafe(out _, out _))
            {
                return false;
            }

            return TrySaveUnsafe(state);
        }
    }

    public TaskbarXamlGuardState ReconcileStartup(
        int currentHostPid,
        Func<uint, long, bool> isSameExplorerRunning,
        long nowUtcTicks,
        string? currentFingerprintKey = null)
    {
        TryReconcileStartup(
            currentHostPid,
            isSameExplorerRunning,
            nowUtcTicks,
            out var state,
            currentFingerprintKey);
        return state;
    }

    public bool TryReconcileStartup(
        int currentHostPid,
        Func<uint, long, bool> isSameExplorerRunning,
        long nowUtcTicks,
        out TaskbarXamlGuardState state,
        string? currentFingerprintKey = null)
    {
        lock (_sync)
        {
            if (!TryLoadUnsafe(out state, out _))
            {
                return false;
            }

            if (TaskbarXamlGuardRules.ReconcileOnStartup(
                    state,
                    currentHostPid,
                    isSameExplorerRunning,
                    nowUtcTicks,
                    currentFingerprintKey))
            {
                _ = TrySaveUnsafe(state);
            }

            return true;
        }
    }

    public bool TryRecordPreInjectionAttempt(
        TaskbarXamlPendingAttempt attempt,
        out TaskbarXamlGuardDecision blockedDecision) =>
        TryRecordAttempt(attempt, reusesLoadedComponent: false, out blockedDecision);

    /// <summary>
    /// Records an attempt that hands a new session to the component already loaded in this
    /// Explorer process. No load happens, so the one-load-per-process limit does not apply;
    /// a tripped key still blocks it and the attempt is watched like a first load.
    /// </summary>
    public bool TryRecordPreRebindAttempt(
        TaskbarXamlPendingAttempt attempt,
        out TaskbarXamlGuardDecision blockedDecision) =>
        TryRecordAttempt(attempt, reusesLoadedComponent: true, out blockedDecision);

    private bool TryRecordAttempt(
        TaskbarXamlPendingAttempt attempt,
        bool reusesLoadedComponent,
        out TaskbarXamlGuardDecision blockedDecision)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state, out _))
            {
                blockedDecision = new TaskbarXamlGuardDecision(
                    false,
                    TaskbarXamlGuardBlockReason.PersistenceFailed,
                    TaskbarXamlGuardRules.PersistenceFailedUserMessage);
                return false;
            }

            var clearedStale = TaskbarXamlGuardRules.ClearTrippedIfKeyChanged(state, attempt.FingerprintKey);
            var decision = reusesLoadedComponent
                ? TaskbarXamlGuardRules.IsTrippedForKey(state, attempt.FingerprintKey)
                    ? new TaskbarXamlGuardDecision(
                        false,
                        TaskbarXamlGuardBlockReason.Tripped,
                        TaskbarXamlGuardRules.TrippedUserMessage)
                    : new TaskbarXamlGuardDecision(true, TaskbarXamlGuardBlockReason.None, string.Empty)
                : TaskbarXamlGuardRules.Evaluate(
                    state,
                    attempt.FingerprintKey,
                    attempt.ExplorerPid,
                    attempt.ExplorerStartUtcTicks);
            if (!decision.Allowed)
            {
                if (clearedStale)
                {
                    _ = TrySaveUnsafe(state);
                }

                blockedDecision = decision;
                return false;
            }

            state.PendingAttempt = attempt;
            TaskbarXamlGuardRules.RecordAttemptedExplorer(state, attempt.ExplorerPid, attempt.ExplorerStartUtcTicks);
            if (!TrySaveUnsafe(state))
            {
                blockedDecision = new TaskbarXamlGuardDecision(
                    false,
                    TaskbarXamlGuardBlockReason.PersistenceFailed,
                    TaskbarXamlGuardRules.PersistenceFailedUserMessage);
                return false;
            }

            blockedDecision = new TaskbarXamlGuardDecision(true, TaskbarXamlGuardBlockReason.None, string.Empty);
            return true;
        }
    }

    /// <summary>
    /// Withdraws the record of a first load that was written but never started, so the
    /// untouched Explorer process can still be loaded later.
    /// </summary>
    public bool ReleaseAttemptedExplorer(uint explorerPid, long explorerStartUtcTicks)
    {
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state, out _))
            {
                return false;
            }

            var released = state.AttemptedExplorers.RemoveAll(entry =>
                entry.ExplorerPid == explorerPid && entry.ExplorerStartUtcTicks == explorerStartUtcTicks) > 0;
            if (state.PendingAttempt is { } pending
                && pending.ExplorerPid == explorerPid
                && pending.ExplorerStartUtcTicks == explorerStartUtcTicks)
            {
                state.PendingAttempt = null;
                released = true;
            }

            return released && TrySaveUnsafe(state);
        }
    }

    public bool ConfirmStability(TaskbarXamlPendingAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state, out _))
            {
                return false;
            }

            if (state.PendingAttempt != attempt)
            {
                return false;
            }

            state.PendingAttempt = null;
            return TrySaveUnsafe(state);
        }
    }

    public bool CancelPendingOnCleanStop(
        TaskbarXamlPendingAttempt attempt,
        bool explorerStillRunningSameStart,
        long nowUtcTicks,
        out bool tripped)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state, out _))
            {
                tripped = false;
                return false;
            }

            if (state.PendingAttempt != attempt)
            {
                tripped = false;
                return false;
            }

            if (!explorerStillRunningSameStart)
            {
                TaskbarXamlGuardRules.TripKey(state, attempt.FingerprintKey, "ExplorerExitedDuringCleanStop", nowUtcTicks);
                tripped = true;
            }
            else
            {
                state.PendingAttempt = null;
                tripped = false;
            }

            return TrySaveUnsafe(state);
        }
    }

    public bool Trip(string fingerprintKey, string reason, long nowUtcTicks)
    {
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state, out _))
            {
                return false;
            }

            TaskbarXamlGuardRules.TripKey(state, fingerprintKey, reason, nowUtcTicks);
            return TrySaveUnsafe(state);
        }
    }

    public bool ResetTrippedForKey(string currentFingerprintKey)
    {
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state, out var status))
            {
                if (status == TaskbarXamlGuardLoadStatus.Corrupt)
                {
                    try
                    {
                        File.Move(_path, _path + ".corrupt", overwrite: true);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        return false;
                    }

                    return TrySaveUnsafe(new TaskbarXamlGuardState());
                }

                return false;
            }

            if (!TaskbarXamlGuardRules.ResetTrippedKey(state, currentFingerprintKey))
            {
                return false;
            }

            return TrySaveUnsafe(state);
        }
    }

    private bool TryLoadUnsafe(out TaskbarXamlGuardState state, out TaskbarXamlGuardLoadStatus status)
    {
        try
        {
            if (!File.Exists(_path))
            {
                state = new TaskbarXamlGuardState();
                status = TaskbarXamlGuardLoadStatus.Missing;
                return true;
            }

            var json = File.ReadAllText(_path, Encoding.UTF8);
            if (TaskbarXamlGuardState.TryParse(json, out var parsed, out status) && parsed is not null)
            {
                state = parsed;
                return true;
            }

            state = new TaskbarXamlGuardState();
            return false;
        }
        catch (FileNotFoundException)
        {
            state = new TaskbarXamlGuardState();
            status = TaskbarXamlGuardLoadStatus.Missing;
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            state = new TaskbarXamlGuardState();
            status = TaskbarXamlGuardLoadStatus.Missing;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            state = new TaskbarXamlGuardState();
            status = TaskbarXamlGuardLoadStatus.IoError;
            return false;
        }
    }

    private bool TrySaveUnsafe(TaskbarXamlGuardState state)
    {
        string? temporaryPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var json = state.Serialize();
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _path, overwrite: true);
            temporaryPath = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}

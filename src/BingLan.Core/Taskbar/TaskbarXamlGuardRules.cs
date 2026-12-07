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

    public static TaskbarXamlGuardState? Parse(string json)
    {
        try
        {
            var state = JsonSerializer.Deserialize<TaskbarXamlGuardState>(json, JsonOptions);
            if (state is null || state.SchemaVersion is < 1 or > CurrentSchemaVersion)
            {
                return null;
            }

            state.AttemptedExplorers ??= [];
            return state;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public static class TaskbarXamlGuardRules
{
    public const string FileName = "taskbar-xaml-guard.json";
    public const int MaxTrackedExplorerAttempts = 8;

    public static readonly TimeSpan StabilityWindow = TimeSpan.FromSeconds(15);

    public const string TrippedUserMessage =
        "此版本的任务栏透明曾触发异常，已自动改用模糊以保持资源管理器稳定；可点击下方“重试透明”再次尝试";

    public const string ExplorerPidExhaustedUserMessage =
        "当前资源管理器会话已达到安全连接上限，暂用模糊；重启资源管理器或重新登录后可再次启用透明";

    public const string PersistenceFailedUserMessage =
        "无法写入任务栏透明保护记录，暂用模糊以保证稳定";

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
    /// Evaluates whether an active post-injection attempt has survived the 15-second stability
    /// window, is still pending, or failed because the targeted Explorer process exited or
    /// changed PID / start time.
    /// </summary>
    public static TaskbarXamlStabilityOutcome EvaluateLiveStability(
        TaskbarXamlPendingAttempt pending,
        uint currentExplorerPid,
        long currentExplorerStartUtcTicks,
        bool recordedExplorerStillRunning,
        bool sessionActive,
        long nowUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(pending);

        if (!recordedExplorerStillRunning
            || (currentExplorerPid != 0
                && (currentExplorerPid != pending.ExplorerPid
                    || currentExplorerStartUtcTicks != pending.ExplorerStartUtcTicks)))
        {
            return TaskbarXamlStabilityOutcome.ExplorerExited;
        }

        var elapsedTicks = nowUtcTicks > pending.StartedAtUtcTicks
            ? nowUtcTicks - pending.StartedAtUtcTicks
            : 0L;
        if (elapsedTicks >= StabilityWindow.Ticks
            && sessionActive
            && currentExplorerPid == pending.ExplorerPid
            && currentExplorerStartUtcTicks == pending.ExplorerStartUtcTicks)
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
            TryLoadUnsafe(out var state);
            return state;
        }
    }

    public bool TryLoad(out TaskbarXamlGuardState state)
    {
        lock (_sync)
        {
            return TryLoadUnsafe(out state);
        }
    }

    public bool TrySave(TaskbarXamlGuardState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_sync)
        {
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
            if (!TryLoadUnsafe(out state))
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
        out TaskbarXamlGuardDecision blockedDecision)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state))
            {
                blockedDecision = new TaskbarXamlGuardDecision(
                    false,
                    TaskbarXamlGuardBlockReason.PersistenceFailed,
                    TaskbarXamlGuardRules.PersistenceFailedUserMessage);
                return false;
            }

            var clearedStale = TaskbarXamlGuardRules.ClearTrippedIfKeyChanged(state, attempt.FingerprintKey);
            var decision = TaskbarXamlGuardRules.Evaluate(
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

    public bool ConfirmStability(TaskbarXamlPendingAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state))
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
            if (!TryLoadUnsafe(out var state))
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
            TryLoadUnsafe(out var state);
            TaskbarXamlGuardRules.TripKey(state, fingerprintKey, reason, nowUtcTicks);
            return TrySaveUnsafe(state);
        }
    }

    public bool ResetTrippedForKey(string currentFingerprintKey)
    {
        lock (_sync)
        {
            if (!TryLoadUnsafe(out var state))
            {
                return false;
            }

            if (!TaskbarXamlGuardRules.ResetTrippedKey(state, currentFingerprintKey))
            {
                return false;
            }

            return TrySaveUnsafe(state);
        }
    }

    private bool TryLoadUnsafe(out TaskbarXamlGuardState state)
    {
        try
        {
            if (!File.Exists(_path))
            {
                state = new TaskbarXamlGuardState();
                return true;
            }

            state = TaskbarXamlGuardState.Parse(File.ReadAllText(_path, Encoding.UTF8))
                ?? new TaskbarXamlGuardState();
            return true;
        }
        catch (FileNotFoundException)
        {
            state = new TaskbarXamlGuardState();
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            state = new TaskbarXamlGuardState();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            state = new TaskbarXamlGuardState();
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

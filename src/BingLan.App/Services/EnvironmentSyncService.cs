using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// Keeps the resident BingLan process environment synchronized with the user's current
/// Windows environment block (<c>userenv.dll!CreateEnvironmentBlock</c>) across self-updates
/// and live <c>WM_SETTINGCHANGE("Environment")</c> broadcasts so launched tools (such as CAD
/// or SDK launchers) always inherit up-to-date variables.
/// </summary>
internal static class EnvironmentSyncService
{
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const int DebounceDelayMs = 250;
    private const int BackgroundMutexTimeoutMs = 5000;
    private const int MaxBlockChars = 1024 * 1024;

    private static readonly object ScheduleGate = new();
    private static readonly SemaphoreSlim RefreshMutex = new(1, 1);
    private static CancellationTokenSource? _debounceCts;
    private static Task? _initialSyncTask;
    private static Task? _inFlightRefresh;
    private static Dictionary<string, string>? _lastKnownOsEnvironment;
    private static long _broadcastGeneration;
    private static long _handledGeneration;
    private static volatile bool _active;

    internal static bool IsPostUpdateRelaunch(IReadOnlyList<string> commandLineArgs)
    {
        for (var i = 0; i < commandLineArgs.Count; i++)
        {
            if (commandLineArgs[i].StartsWith("--update-ready-event=", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static void Start(bool fullSyncOnStartup = false)
    {
        lock (ScheduleGate)
        {
            _active = true;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
            var task = Task.Run(() => fullSyncOnStartup
                ? ExecuteRefreshAsync(fullSync: true)
                : CaptureBaselineOnlyAsync());
            _initialSyncTask = task;
            _inFlightRefresh = task;
        }
    }

    internal static void Stop()
    {
        lock (ScheduleGate)
        {
            _active = false;
            _handledGeneration = _broadcastGeneration;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }

    internal static void NotifyEnvironmentBroadcast()
    {
        if (!_active)
        {
            return;
        }

        CancellationToken cancelSignal;
        lock (ScheduleGate)
        {
            if (!_active)
            {
                return;
            }

            _broadcastGeneration++;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            cancelSignal = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DebounceDelayMs, cancelSignal).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!_active)
            {
                return;
            }

            Task refreshTask;
            lock (ScheduleGate)
            {
                if (!_active || _broadcastGeneration <= _handledGeneration)
                {
                    return;
                }

                refreshTask = Task.Run(() => ExecuteRefreshAsync(fullSync: false));
                _inFlightRefresh = refreshTask;
            }

            await refreshTask.ConfigureAwait(false);
        });
    }

    /// <summary>
    /// Waits up to <paramref name="maxWaitMs"/> for any pending or in-flight environment refresh
    /// before starting a child process; proceeds once the timeout elapses so launches never stall indefinitely.
    /// </summary>
    internal static async Task EnsureFreshBeforeLaunchAsync(int maxWaitMs = 250)
    {
        if (!_active)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        Task? taskToWait;
        lock (ScheduleGate)
        {
            if (_active && _broadcastGeneration > _handledGeneration)
            {
                _debounceCts?.Cancel();
                _debounceCts?.Dispose();
                _debounceCts = null;
                _inFlightRefresh = Task.Run(() => ExecuteRefreshAsync(fullSync: false));
            }

            taskToWait = _inFlightRefresh;
        }

        if (taskToWait is { IsCompleted: false })
        {
            await Task.WhenAny(taskToWait, Task.Delay(maxWaitMs)).ConfigureAwait(false);
        }

        var remainingMs = Math.Max(0, maxWaitMs - (int)sw.ElapsedMilliseconds);
        if (await RefreshMutex.WaitAsync(remainingMs).ConfigureAwait(false))
        {
            RefreshMutex.Release();
        }
    }

    private static async Task CaptureBaselineOnlyAsync()
    {
        if (!await RefreshMutex.WaitAsync(BackgroundMutexTimeoutMs).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_lastKnownOsEnvironment is not null)
            {
                return;
            }

            var fresh = TryReadWindowsUserEnvironment();
            if (fresh is { Count: > 0 })
            {
                _lastKnownOsEnvironment = fresh;
            }
        }
        finally
        {
            RefreshMutex.Release();
        }
    }

    private static async Task ExecuteRefreshAsync(bool fullSync)
    {
        if (!fullSync)
        {
            Task? initialTask;
            lock (ScheduleGate)
            {
                initialTask = _initialSyncTask;
            }

            if (initialTask is { IsCompleted: false })
            {
                try
                {
                    await initialTask.ConfigureAwait(false);
                }
                catch
                {
                    // Fall through to upsert-only live sync if baseline capture faulted.
                }
            }
        }

        if (!await RefreshMutex.WaitAsync(BackgroundMutexTimeoutMs).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            long snapshotGen;
            lock (ScheduleGate)
            {
                if (!fullSync && _broadcastGeneration <= _handledGeneration)
                {
                    return;
                }

                snapshotGen = _broadcastGeneration;
            }

            var fresh = TryReadWindowsUserEnvironment();
            if (fresh is null || fresh.Count == 0)
            {
                return;
            }

            var previousOs = _lastKnownOsEnvironment;
            var current = SnapshotCurrentProcessEnvironment();
            var delta = fullSync
                ? EnvironmentBlockRules.ComputeDelta(current, fresh)
                : EnvironmentBlockRules.ComputeLiveBroadcastDelta(previousOs, fresh, current);

            if (delta.HasChanges)
            {
                foreach (var (key, value) in delta.Upserts)
                {
                    Environment.SetEnvironmentVariable(key, value, EnvironmentVariableTarget.Process);
                }

                foreach (var removedKey in delta.Removals)
                {
                    Environment.SetEnvironmentVariable(removedKey, null, EnvironmentVariableTarget.Process);
                }

                RuntimeDiagnostics.Record(
                    "EnvironmentSync",
                    $"applied mode={(fullSync ? "full" : "incremental")} upserts={delta.Upserts.Count} removals={delta.Removals.Count}");
            }

            _lastKnownOsEnvironment = fresh;
            lock (ScheduleGate)
            {
                if (_handledGeneration < snapshotGen)
                {
                    _handledGeneration = snapshotGen;
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.Write($"环境变量同步跳过：{exception.GetType().Name}");
        }
        finally
        {
            RefreshMutex.Release();
        }
    }

    private static Dictionary<string, string> SnapshotCurrentProcessEnvironment()
    {
        var snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && key.Length > 0 && entry.Value is string value)
            {
                snapshot[key] = value;
            }
        }

        return snapshot;
    }

    private static unsafe Dictionary<string, string>? TryReadWindowsUserEnvironment()
    {
        using var process = Process.GetCurrentProcess();
        if (!OpenProcessToken(process.Handle, TokenQuery | TokenDuplicate, out var accessHandle) || accessHandle == 0)
        {
            return null;
        }

        try
        {
            if (!CreateEnvironmentBlock(out var block, accessHandle, bInherit: false) || block == 0)
            {
                return null;
            }

            try
            {
                var chars = (char*)block;
                var length = 0;
                while (length + 1 < MaxBlockChars && !(chars[length] == '\0' && chars[length + 1] == '\0'))
                {
                    length++;
                }

                return length == 0 || length + 1 >= MaxBlockChars
                    ? null
                    : EnvironmentBlockRules.ParseUnicodeBlock(new ReadOnlySpan<char>(chars, length + 1));
            }
            finally
            {
                _ = DestroyEnvironmentBlock(block);
            }
        }
        finally
        {
            _ = CloseHandle(accessHandle);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(
        out nint lpEnvironment,
        nint hToken,
        [MarshalAs(UnmanagedType.Bool)] bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(nint lpEnvironment);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}

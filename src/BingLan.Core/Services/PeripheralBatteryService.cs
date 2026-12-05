using System.Text.Json;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>Reads peripheral battery snapshots and shares one bounded refresh/backoff schedule.</summary>
public sealed class PeripheralBatteryService
{
    public static readonly TimeSpan SuccessRefreshInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan BaseRetryDelay = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    private readonly Func<CancellationToken, Task<PeripheralBatterySnapshot?>> _readSnapshot;
    private readonly TimeProvider _time;
    private readonly bool _isCachedSource;
    private readonly object _gate = new();
    private PeripheralBatterySnapshot _snapshot = PeripheralBatterySnapshot.Empty;
    private DateTimeOffset _nextAttemptAt = DateTimeOffset.MinValue;
    private int _consecutiveFailures;
    private Task<PeripheralBatterySnapshot>? _refresh;

    public PeripheralBatteryService(
        Func<CancellationToken, Task<string?>> read,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        _time = time ?? TimeProvider.System;
        _isCachedSource = false;
        _readSnapshot = async cancellationToken =>
        {
            var json = await read(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new JsonException("No BatteryHub output.");
            }
            return Parse(json, _time.GetUtcNow());
        };
    }

    private PeripheralBatteryService(
        Func<CancellationToken, Task<PeripheralBatterySnapshot?>> readSnapshot,
        TimeProvider? time,
        bool isCachedSource)
    {
        _readSnapshot = readSnapshot ?? throw new ArgumentNullException(nameof(readSnapshot));
        _time = time ?? TimeProvider.System;
        _isCachedSource = isCachedSource;
    }

    /// <summary>
    /// Creates a service backed by a provider that returns <see cref="PeripheralBatterySnapshot"/> directly
    /// (for example <c>MyFinderBatteryCacheReader.ReadSnapshotAsync</c> or a custom BatteryHub provider).
    /// </summary>
    public static PeripheralBatteryService Create(
        Func<CancellationToken, Task<PeripheralBatterySnapshot?>> readSnapshot,
        TimeProvider? time = null,
        bool isCachedSource = false) =>
        new(readSnapshot, time, isCachedSource);

    public PeripheralBatterySnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    /// <summary>True when the last reading is older than the scheduled cadence, or never taken.</summary>
    public bool IsAutomaticRefreshDue()
    {
        lock (_gate)
        {
            return _refresh is not { IsCompleted: false } && _time.GetUtcNow() >= _nextAttemptAt;
        }
    }

    public Task<PeripheralBatterySnapshot> RefreshAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_refresh is { IsCompleted: false } inFlight)
            {
                return inFlight.WaitAsync(cancellationToken);
            }
            if (!force && _time.GetUtcNow() < _nextAttemptAt)
            {
                return Task.FromResult(_snapshot);
            }

            var completion = new TaskCompletionSource<PeripheralBatterySnapshot>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _refresh = completion.Task;
            _ = ReadAndPublishAsync(completion, cancellationToken);
            // The owner can release the scan slot once the provider has finished shutting down.
            return completion.Task;
        }
    }

    private async Task ReadAndPublishAsync(
        TaskCompletionSource<PeripheralBatterySnapshot> completion,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await _readSnapshot(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot is null)
            {
                throw new JsonException("No peripheral battery snapshot returned.");
            }

            var completedAt = _time.GetUtcNow();
            lock (_gate)
            {
                // Providers may finish after cancellation even when they ignore their token.
                cancellationToken.ThrowIfCancellationRequested();
                if (snapshot.Status == PeripheralBatteryStatus.SourceUnavailable)
                {
                    PublishFailureLocked(completedAt, snapshot.ErrorMessage, snapshot.IsCachedSource);
                    completion.TrySetResult(_snapshot);
                    return;
                }

                _snapshot = snapshot;
                _consecutiveFailures = 0;
                _nextAttemptAt = completedAt + SuccessRefreshInterval;
            }
            completion.TrySetResult(snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            completion.TrySetCanceled(cancellationToken);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                var errorMessage = ex is JsonException
                    ? "外设电量来源返回的数据无效。"
                    : "暂时无法读取外设电量。";
                PublishFailureLocked(_time.GetUtcNow(), errorMessage, _isCachedSource || _snapshot.IsCachedSource);
                completion.TrySetResult(_snapshot);
            }
        }
    }

    private void PublishFailureLocked(DateTimeOffset nowUtc, string? errorMessage, bool isCachedSource)
    {
        _consecutiveFailures = Math.Min(_consecutiveFailures + 1, 5);
        var delay = TimeSpan.FromTicks(Math.Min(
            BaseRetryDelay.Ticks << (_consecutiveFailures - 1),
            MaxRetryDelay.Ticks));
        _nextAttemptAt = nowUtc + delay;
        _snapshot = _snapshot with
        {
            Status = _snapshot.UpdatedAt is null
                ? PeripheralBatteryStatus.SourceUnavailable
                : PeripheralBatteryStatus.Stale,
            ErrorMessage = string.IsNullOrWhiteSpace(errorMessage)
                ? "暂时无法读取外设电量。"
                : errorMessage,
            IsCachedSource = _snapshot.IsCachedSource || isCachedSource
        };
    }

    /// <summary>Maps the documented BatteryHub v1.1.1 --json top-level array.</summary>
    public static PeripheralBatterySnapshot Parse(string json, DateTimeOffset updatedAt)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("BatteryHub output must be an array.");
        }

        var devices = new List<PeripheralDevice>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("BatteryHub device must be an object.");
            }
            var key = GetString(element, "key");
            if (key.Length == 0 || !keys.Add(key))
            {
                continue;
            }
            var name = GetString(element, "name");
            devices.Add(new PeripheralDevice(
                key,
                name.Length > 0 ? name : "未命名设备",
                ParseKind(GetString(element, "kind")),
                GetString(element, "via"),
                GetPercent(element),
                GetBool(element, "charging"),
                GetBool(element, "asleep"),
                GetBool(element, "connected")));
        }

        return new PeripheralBatterySnapshot(
            PeripheralBatteryStatus.Fresh, devices.AsReadOnly(), updatedAt);
    }

    internal static PeripheralDeviceKind ParseKind(string kind) => kind.ToLowerInvariant() switch
    {
        "mouse" => PeripheralDeviceKind.Mouse,
        "headset" or "headphone" or "earphone" or "earbuds" => PeripheralDeviceKind.Headset,
        "keyboard" => PeripheralDeviceKind.Keyboard,
        "gamepad" or "controller" => PeripheralDeviceKind.Gamepad,
        "phone" => PeripheralDeviceKind.Phone,
        _ => PeripheralDeviceKind.Other
    };

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static int GetPercent(JsonElement element) =>
        element.TryGetProperty("percent", out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var percent) &&
        percent is >= 0 and <= 100 ? percent : -1;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

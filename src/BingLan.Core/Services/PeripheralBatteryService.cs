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
    private readonly object _gate = new();
    private PeripheralBatterySnapshot _snapshot = PeripheralBatterySnapshot.Empty;
    private DateTimeOffset _nextAttemptAt = DateTimeOffset.MinValue;
    private int _consecutiveFailures;
    private Task<PeripheralBatterySnapshot>? _refresh;

    private PeripheralBatteryService(
        Func<CancellationToken, Task<PeripheralBatterySnapshot?>> readSnapshot,
        TimeProvider? time)
    {
        _readSnapshot = readSnapshot ?? throw new ArgumentNullException(nameof(readSnapshot));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Creates a service backed by a provider that returns snapshots, such as the Windows reader.</summary>
    public static PeripheralBatteryService Create(
        Func<CancellationToken, Task<PeripheralBatterySnapshot?>> readSnapshot,
        TimeProvider? time = null) =>
        new(readSnapshot, time);

    public PeripheralBatterySnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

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
                    PublishFailureLocked(completedAt, snapshot.ErrorMessage);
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
                PublishFailureLocked(_time.GetUtcNow(), errorMessage);
                completion.TrySetResult(_snapshot);
            }
        }
    }

    private void PublishFailureLocked(DateTimeOffset nowUtc, string? errorMessage)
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
                : errorMessage
        };
    }
}

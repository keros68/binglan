using BingLan.App.Interop;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

/// <summary>
/// Shared event-driven Windows SMTC media service for the now-playing module.
/// Zero background polling and zero disk caching of media metadata.
/// </summary>
internal sealed class SmtcMediaService : IDisposable
{
    private readonly object _sync = new();
    private readonly object _nativeLifecycleGate = new();

    private bool _started;
    private bool _disposed;
    private SmtcMediaSnapshot _snapshot = SmtcMediaSnapshot.Empty;

    internal SmtcMediaService()
    {
    }

    /// <summary>Raised when SMTC playback metadata or timeline change.</summary>
    internal event Action? Changed;

    internal SmtcMediaSnapshot CurrentSnapshot
    {
        get
        {
            lock (_sync)
            {
                return _snapshot;
            }
        }
    }

    internal void EnsureStarted()
    {
        var startedNative = false;
        lock (_nativeLifecycleGate)
        {
            lock (_sync)
            {
                if (_disposed || _started)
                {
                    return;
                }
                _started = true;
            }

            if (!SmtcNativeInterop.Start(OnNativeChanged))
            {
                lock (_sync)
                {
                    _started = false;
                }
                return;
            }

            bool stillActive;
            lock (_sync)
            {
                stillActive = _started && !_disposed;
            }
            if (!stillActive)
            {
                SmtcNativeInterop.Shutdown();
                return;
            }

            startedNative = true;
        }

        if (startedNative && SmtcNativeInterop.TryGetSnapshot(out var initial))
        {
            ApplySnapshot(initial);
        }
    }

    internal bool SendCommand(SmtcCommand command)
    {
        lock (_sync)
        {
            if (!_started || _disposed)
            {
                return false;
            }
        }

        return SmtcNativeInterop.SendCommand(command);
    }

    internal void Stop()
    {
        var hadContent = false;

        lock (_nativeLifecycleGate)
        {
            var wasRunning = false;
            lock (_sync)
            {
                wasRunning = _started;
                hadContent = _snapshot.HasSession;
                _started = false;
                _snapshot = SmtcMediaSnapshot.Empty;
            }

            if (wasRunning)
            {
                SmtcNativeInterop.Shutdown();
            }
        }

        if (hadContent)
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        Stop();
    }

    private void OnNativeChanged()
    {
        if (!SmtcNativeInterop.TryGetSnapshot(out var snapshot))
        {
            return;
        }

        ApplySnapshot(snapshot);
    }

    private void ApplySnapshot(SmtcMediaSnapshot snapshot)
    {
        bool snapshotChanged;
        lock (_sync)
        {
            if (!_started || _disposed)
            {
                return;
            }

            snapshotChanged = snapshot != _snapshot;
            _snapshot = snapshot;
        }

        if (snapshotChanged)
        {
            Changed?.Invoke();
        }
    }
}

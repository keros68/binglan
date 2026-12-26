namespace BingLan.Core.Taskbar;

/// <summary>Bounds guard restarts during one user-requested full-hide session.</summary>
public sealed class TaskbarGuardRecovery
{
    public const int MaximumRestarts = 2;
    public const int RestartDelayMs = 2000;
    private int _exits;
    private int? _pendingRequest;

    public bool ReserveRestart(int request)
    {
        _pendingRequest = _exits < MaximumRestarts ? request : null;
        if (_pendingRequest.HasValue) _exits++;
        return _pendingRequest.HasValue;
    }

    public bool TakeRestartAfterRestore(int currentRequest)
    {
        var pending = _pendingRequest;
        _pendingRequest = null;
        return pending == currentRequest;
    }

    // Successful startup and temporary tray/game-mode changes keep the same budget.
    public void Reset()
    {
        _exits = 0;
        _pendingRequest = null;
    }
}

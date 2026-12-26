namespace BingLan.Core.Taskbar;

/// <summary>Bounds guard restarts during one user-requested full-hide session.</summary>
public sealed class TaskbarGuardRecovery
{
    public const int MaximumRestarts = 2;
    public const int RestartDelayMs = 2000;
    private enum Phase { Ready, Restoring, Waiting, Stopped }
    private Phase _phase;
    private int _exits;
    private int _delayId;

    public bool BlocksStart => _phase != Phase.Ready;
    public bool Stopped => _phase == Phase.Stopped;

    public bool ReserveRestart()
    {
        if (BlocksStart) return false;
        _phase = ++_exits <= MaximumRestarts ? Phase.Restoring : Phase.Stopped;
        return !Stopped;
    }

    public int? BeginDelayAfterRestore()
    {
        if (_phase != Phase.Restoring) return null;
        _phase = Phase.Waiting;
        return ++_delayId;
    }

    // Temporary tray and game-mode changes cannot shorten the delay. Only the current
    // delay can unblock startup; the coordinator rechecks the current user settings.
    public bool FinishDelay(int delayId)
    {
        if (_phase != Phase.Waiting || delayId != _delayId) return false;
        _phase = Phase.Ready;
        return true;
    }

    // Successful startup and temporary tray/game-mode changes keep the same budget.
    public void Reset()
    {
        _exits = 0;
        _phase = Phase.Ready;
    }
}

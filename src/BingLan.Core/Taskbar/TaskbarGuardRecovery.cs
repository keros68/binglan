namespace BingLan.Core.Taskbar;

/// <summary>Serializes full-hide restarts after confirmed restoration of the native taskbar.</summary>
public sealed class TaskbarGuardRecovery
{
    public const int MaximumRestarts = 2;
    public const int RestartDelayMs = 2000;
    private const int DisplayRecoveryWindowMs = 30_000;
    private const int MaximumDisplayRestarts = 2;
    private enum Phase { Ready, Restoring, Waiting, Stopped }
    private Phase _phase;
    private int _exits;
    private long? _lastDisplayChange;
    private int _displayRestarts;
    private int _delayId;

    public bool BlocksStart => _phase != Phase.Ready;
    public bool Stopped => _phase == Phase.Stopped;

    public bool ReserveRestart()
    {
        if (BlocksStart) return false;
        _phase = ++_exits <= MaximumRestarts ? Phase.Restoring : Phase.Stopped;
        return !Stopped;
    }

    // Monitor broadcasts during a single wake share a retry budget, even across restarts.
    public void NoteDisplayChangeOrResume(long now)
    {
        if (_lastDisplayChange is not { } last || now - last >= DisplayRecoveryWindowMs)
            _displayRestarts = 0;
        _lastDisplayChange = now;
    }

    public bool ReserveDisplayRestart(long now)
    {
        if (BlocksStart || _lastDisplayChange is not { } last || now - last >= DisplayRecoveryWindowMs
            || _displayRestarts >= MaximumDisplayRestarts) return false;
        _displayRestarts++;
        _phase = Phase.Restoring;
        return true;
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
        _lastDisplayChange = null;
        _displayRestarts = 0;
        _phase = Phase.Ready;
    }
}

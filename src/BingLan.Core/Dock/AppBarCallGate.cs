using System.Diagnostics.CodeAnalysis;

namespace BingLan.Core.Dock;

/// <summary>
/// AppBar calls cannot be cancelled. Keep one worker per owner and order the
/// release of a reservation after any outstanding call for that window.
/// </summary>
public sealed class AppBarCallGate
{
    private readonly object _gate = new();
    private Task _pending = Task.CompletedTask;

    public bool TryInvoke<T>(Func<T> call, TimeSpan budget, [MaybeNullWhen(false)] out T result,
        Action<Task<T>>? onTimeout = null)
    {
        result = default;
        Task<T> worker;
        lock (_gate)
        {
            if (!_pending.IsCompleted) return false;
            _pending = worker = Task.Run(call);
        }

        if (!Wait(worker, budget))
        {
            onTimeout?.Invoke(worker);
            return false;
        }
        if (!worker.IsCompletedSuccessfully) return false;
        result = worker.Result;
        return true;
    }

    public void Release(Action release, TimeSpan budget)
    {
        Task worker;
        lock (_gate)
        {
            _pending = worker = _pending.ContinueWith(_ => release(), TaskScheduler.Default);
        }
        Wait(worker, budget);
    }

    public bool WaitUntilIdle(TimeSpan budget)
    {
        Task worker;
        lock (_gate) worker = _pending;
        return Wait(worker, budget);
    }

    private static bool Wait(Task worker, TimeSpan budget)
    {
        try { return worker.Wait(budget); }
        catch (AggregateException exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            return true; // Faulted, so no late native work remains.
        }
    }
}

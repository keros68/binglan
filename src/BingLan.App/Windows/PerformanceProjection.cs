using System.Windows.Threading;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>Retain one sample per surface. A busy dispatcher only needs to draw the latest one.</summary>
internal sealed class PerformanceProjection
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _flush;
    private volatile PerformanceSnapshot? _latest;
    private volatile bool _active;
    private int _queued;

    internal PerformanceProjection(Dispatcher dispatcher, Action<PerformanceSnapshot> render)
    {
        _dispatcher = dispatcher;
        _flush = () =>
        {
            // Clear before reading to avoid losing an update racing with this callback.
            Volatile.Write(ref _queued, 0);
            if (_active && _latest is { } sample) render(sample);
        };
    }

    internal PerformanceSnapshot? Latest => _latest;

    internal bool Active
    {
        get => _active;
        set => _active = value;
    }

    internal void Receive(PerformanceSnapshot snapshot)
    {
        _latest = snapshot;
        if (_active && Interlocked.Exchange(ref _queued, 1) == 0) _dispatcher.BeginInvoke(_flush);
    }
}

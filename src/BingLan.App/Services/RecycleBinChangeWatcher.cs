using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>
/// Tells subscribers when the Recycle Bin's contents change (an item deleted into it, restored
/// or the bin emptied), so a tile showing its full/empty icon can reload it. One shell change
/// registration on a message-only window, held only while someone subscribes; bursts of
/// notifications (emptying a full bin sends many) collapse into one callback. UI thread only.
/// </summary>
internal static class RecycleBinChangeWatcher
{
    private const int WmShellChange = 0x0400 + 0x1B1; // WM_USER-based private message
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(400);

    private static readonly List<Action> Subscribers = [];
    private static HwndSource? s_window;
    private static uint s_registration;
    private static nint s_pidl;
    private static DispatcherTimer? s_settleTimer;

    /// <summary>Calls <paramref name="changed"/> on the UI thread after the bin changes; dispose to stop.</summary>
    internal static IDisposable Subscribe(Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        Subscribers.Add(changed);
        if (Subscribers.Count == 1)
        {
            Start();
        }
        return new Subscription(changed);
    }

    private static void Unsubscribe(Action changed)
    {
        if (Subscribers.Remove(changed) && Subscribers.Count == 0)
        {
            Stop();
        }
    }

    private static void Start()
    {
        try
        {
            if (ShellChangeNotifyNativeMethods.SHGetSpecialFolderLocation(
                    0, ShellChangeNotifyNativeMethods.CsidlBitBucket, out var pidl) != 0 || pidl == 0)
            {
                return;
            }
            s_pidl = pidl;
            s_window = new HwndSource(new HwndSourceParameters("BingLanRecycleBinWatch")
            {
                ParentWindow = new nint(-3), // HWND_MESSAGE
                WindowStyle = 0
            });
            s_window.AddHook(WndProc);
            s_registration = ShellChangeNotifyNativeMethods.SHChangeNotifyRegister(
                s_window.Handle,
                ShellChangeNotifyNativeMethods.ShcnrfShellLevel
                    | ShellChangeNotifyNativeMethods.ShcnrfInterruptLevel
                    | ShellChangeNotifyNativeMethods.ShcnrfNewDelivery,
                ShellChangeNotifyNativeMethods.ShcneAllEvents,
                WmShellChange,
                1,
                [new ShellChangeNotifyNativeMethods.ShChangeNotifyEntry { Pidl = pidl, Recursive = true }]);
            if (s_registration == 0)
            {
                Stop();
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException
            or System.ComponentModel.Win32Exception)
        {
            StartupLog.Write($"回收站变化监听未启动：{exception.GetType().Name}");
            Stop();
        }
    }

    private static void Stop()
    {
        s_settleTimer?.Stop();
        if (s_registration != 0)
        {
            ShellChangeNotifyNativeMethods.SHChangeNotifyDeregister(s_registration);
            s_registration = 0;
        }
        if (s_window is not null)
        {
            s_window.RemoveHook(WndProc);
            s_window.Dispose();
            s_window = null;
        }
        if (s_pidl != 0)
        {
            ShellChangeNotifyNativeMethods.CoTaskMemFree(s_pidl);
            s_pidl = 0;
        }
    }

    private static nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmShellChange)
        {
            return 0;
        }

        handled = true;
        var locked = ShellChangeNotifyNativeMethods.SHChangeNotification_Lock(wParam, (uint)lParam, out _, out _);
        if (locked != 0)
        {
            ShellChangeNotifyNativeMethods.SHChangeNotification_Unlock(locked);
        }

        s_settleTimer ??= CreateSettleTimer();
        s_settleTimer.Stop();
        s_settleTimer.Start();
        return 0;
    }

    private static DispatcherTimer CreateSettleTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SettleDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var subscriber in Subscribers.ToArray())
            {
                subscriber();
            }
        };
        return timer;
    }

    private sealed class Subscription(Action changed) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Unsubscribe(changed);
        }
    }
}

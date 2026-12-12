using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Security.Principal;
using BingLan.Core.Taskbar;
using BingLan.App.Interop;

namespace BingLan.App.Taskbar;

internal static class TaskbarFullHideRecovery
{
    internal const string GuardImageName = "BingLan.TaskbarGuard.exe";
    internal const string GuardSwitch = "--watch-taskbar-host";
    private const string RecoveryMutexPrefix = @"Global\BingLan.TaskbarFullHide.Recovery.";
    private static readonly string JournalPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BingLanWidgets", "taskbar-full-hide-recovery.json");

    private static string EventName(Guid run, string kind) => $@"Local\BingLan.TaskbarFullHide.{kind}.{run:N}";

    internal static bool Write(TaskbarFullHideJournal journal) => WithLock(() =>
    {
        if (Read() is not null) return false;
        Save(journal, overwrite: false);
        return true;
    });

    internal static bool Update(TaskbarFullHideJournal journal) => WithLock(() =>
    {
        if (Read()?.RunId != journal.RunId) return false;
        Save(journal, overwrite: true);
        return true;
    });

    // A queued style change must never run after restoration or against a replacement shell.
    internal static bool WithCurrentShell(TaskbarFullHideJournal journal, Func<bool> work) =>
        WithLock(() => journal.Shell is { } shell && Read()?.RunId == journal.RunId
            && TaskbarFullHideWindows.ReadExplorerStart(shell.ExplorerPid) == shell.ExplorerStartedUtcTicks
            && work());

    private static void Save(TaskbarFullHideJournal journal, bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(JournalPath)!);
        var temporary = JournalPath + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, journal);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, JournalPath, overwrite);
    }

    internal static bool Restore(TaskbarFullHideJournal? known = null, int attempts = 2)
    {
        TaskbarFullHideWindows? windows = null;
        Guid? run = null;
        var requested = new HashSet<(nint Window, uint Pid)>();
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var stopRetrying = false;
            if (WithLock(RestoreOnce)) return true;
            if (stopRetrying) return false;
            if (attempt + 1 < attempts) Thread.Sleep(100);

            bool RestoreOnce()
            {
                TaskbarFullHideJournal? journal;
                var invalid = false;
                try { journal = Read(); }
                catch (InvalidDataException)
                {
                    journal = known;
                    invalid = true;
                }

                if (journal is null && !invalid)
                {
                    if (known is null) return true;
                    // The record vanished while this host still owns the hidden bars.
                    journal = known;
                }
                if ((known?.RunId ?? run) is { } expectedRun && !invalid && journal?.RunId != expectedRun)
                {
                    stopRetrying = true;
                    return false;
                }
                if (known is null && journal is not null)
                {
                    using var host = OpenProcess(journal.HostPid);
                    if (host is { HasExited: false } && host.StartTime.ToUniversalTime().Ticks == journal.HostStartedUtcTicks)
                    {
                        stopRetrying = true;
                        return false;
                    }
                }

                run = journal?.RunId;
                windows ??= new TaskbarFullHideWindows(journal?.Shell);
                var (primary, pid, _, bars) = windows.Read();
                if (primary == 0) return false;

                var restored = TaskbarFullHideRules.ApplyToAll(bars,
                    window => TaskbarVisibilityMask.Restore(window, pid));
                restored &= TaskbarFullHideRules.ApplyToAll(bars, window =>
                    !TaskbarVisibilityMask.Owns(window)
                    && TaskbarFullHideWindows.ApplyInput(window, pid, enabled: true));
                if (restored && journal is not null)
                {
                    restored = TaskbarFullHideWindows.SetFlags(primary, pid, journal.OriginalAppBarFlags);
                    if (restored
                        && (journal.OriginalAppBarFlags & TaskbarNativeMethods.AbsAutoHide) == 0
                        && TaskbarAdapter.IsAutoHideStored() == true)
                    {
                        // The live flags already show the bars; the bit Windows stores for the
                        // next sign-in is read back after clearing. If it stuck, a marker has it
                        // cleared on a later start or mode change; this record is not kept for
                        // it, because a kept record would stop the next full hide from starting.
                        if (!ClearStoredAutoHideVerified())
                        {
                            TaskbarStoredAutoHideCleanup.MarkPending(TaskbarAdapter.StoredAutoHideMarkerPath);
                        }
                    }
                }
                restored &= TaskbarFullHideRules.ApplyToAll(bars, window =>
                {
                    if (TaskbarVisibilityMask.Owns(window)) return false;
                    // Put a show request after any earlier asynchronous hide for this window.
                    var forceShow = DockNativeMethods.IsWindowEnabled(window) && requested.Add((window, pid));
                    return TaskbarFullHideWindows.ApplyVisibility(window, pid, show: true, forceRequest: forceShow);
                });
                if (!restored || TaskbarFullHideWindows.PidOf(primary) != pid) return false;

                // With no readable original flags, retain the current Windows setting and
                // preserve the damaged record for inspection without blocking later sessions.
                if (invalid)
                    File.Move(JournalPath, JournalPath + $".{Guid.NewGuid():N}.invalid");
                else
                    File.Delete(JournalPath);
                if (run is { } id && EventWaitHandle.TryOpenExisting(EventName(id, "Stop"), out var stop))
                {
                    using (stop) stop.Set();
                }
                return true;
            }
        }
        return false;
    }

    internal static EventWaitHandle CreateReadyEvent(Guid run) =>
        new(false, EventResetMode.ManualReset, EventName(run, "Ready"));

    internal static EventWaitHandle CreateStopEvent(Guid run) =>
        new(false, EventResetMode.ManualReset, EventName(run, "Stop"));

    internal static int Watch(Guid run)
    {
        try
        {
            if (Read() is not { } journal || journal.RunId != run) return 1;
            using var host = OpenProcess(journal.HostPid);
            if (host is { HasExited: false } && host.StartTime.ToUniversalTime().Ticks == journal.HostStartedUtcTicks
                && EventWaitHandle.TryOpenExisting(EventName(run, "Stop"), out var stop))
            {
                using (stop)
                using (var ended = new ProcessWaitHandle(host))
                {
                    if (EventWaitHandle.TryOpenExisting(EventName(run, "Ready"), out var ready))
                    {
                        using (ready) ready.Set();
                    }
                    if (WaitHandle.WaitAny([stop, ended]) == 0) return 0;
                    return Restore(journal, attempts: 30) ? 0 : 1;
                }
            }
            return Restore(attempts: 30) ? 0 : 1;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Restore(attempts: 30) ? 0 : 1;
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        internal ProcessWaitHandle(Process process) =>
            SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(process.Handle, ownsHandle: false);
    }

    private static bool ClearStoredAutoHideVerified() =>
        TaskbarAdapter.TryClearStoredAutoHideBit() && TaskbarAdapter.IsAutoHideStored() != true;

    private static TaskbarFullHideJournal? Read()
    {
        try
        {
            return TaskbarFullHideJournal.Parse(File.ReadAllText(JournalPath))
                ?? throw new InvalidDataException("任务栏恢复记录无法读取。");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static Process? OpenProcess(int pid)
    {
        try { return Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
    }

    private static bool WithLock(Func<bool> work)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            using var mutex = new Mutex(false, RecoveryMutexPrefix + identity.User!.Value);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(4))) return false;
            }
            catch (AbandonedMutexException) { }
            try { return work(); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or Win32Exception or InvalidOperationException or ArgumentException)
        {
            Debug.WriteLine(exception);
            return false;
        }
    }
}

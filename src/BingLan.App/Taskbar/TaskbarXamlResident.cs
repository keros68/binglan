using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using BingLan.Core.Taskbar;

namespace BingLan.App.Taskbar;

/// <summary>
/// Host side of the rendezvous the taskbar component keeps in Explorer. Handles are held
/// only for the duration of one call, so a recycled process id never meets a stale object.
/// </summary>
internal static class TaskbarXamlResident
{
    private const string ComponentFileName = "BingLan.Taskbar.Xaml.dll";
    private const int InvalidArgumentResult = unchecked((int)0x80070057);
    private const int NotFoundResult = unchecked((int)0x80070490);
    // Another host may hold the gate for the whole of its own first load.
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan BindTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan AnswerPollDelay = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// Whether Explorer already holds a component a new session can be handed to. One that
    /// is still settling in counts: the hand-over waits for it.
    /// </summary>
    internal static bool CanRebind(uint explorerPid) =>
        TryReadState(explorerPid, out var state) && TaskbarXamlResidentRules.CanRebind(state);

    /// <summary>
    /// Whether any version of the component is in Explorer: one that published a rendezvous
    /// in any state, or an image among Explorer's modules. A version without the rendezvous
    /// cannot be reused, and loading a second one is not permitted.
    /// </summary>
    internal static bool IsComponentLoaded(uint explorerPid)
    {
        if (explorerPid == 0) return false;
        if (TryReadState(explorerPid, out _)) return true;
        try
        {
            using var process = Process.GetProcessById((int)explorerPid);
            foreach (ProcessModule module in process.Modules)
            {
                using (module)
                {
                    if (string.Equals(module.ModuleName, ComponentFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException
            or ArgumentException or NotSupportedException)
        {
            // An unreadable module list is not evidence of a component; the persistent
            // breaker still covers a first load that goes wrong.
            return false;
        }
    }

    /// <summary>
    /// Hands <paramref name="sessionMappingName"/> to the component in Explorer and returns
    /// its HRESULT. Never loads anything into Explorer.
    /// </summary>
    internal static int Rebind(uint explorerPid, string sessionMappingName, CancellationToken cancellationToken)
    {
        if (explorerPid == 0 || !TaskbarXamlResidentRules.FitsSessionName(sessionMappingName))
        {
            return InvalidArgumentResult;
        }

        return RunGated(
            explorerPid,
            () => RebindGated(explorerPid, sessionMappingName, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Runs the one permitted load for this Explorer process. If the component turns out to
    /// be there already, loaded by another host in the meantime, the session is handed to it
    /// instead; a component that is there but cannot take a session rules the load out.
    /// </summary>
    internal static int LoadOrRebind(
        uint explorerPid,
        string sessionMappingName,
        Func<int> load,
        CancellationToken cancellationToken)
    {
        if (explorerPid == 0 || !TaskbarXamlResidentRules.FitsSessionName(sessionMappingName))
        {
            return InvalidArgumentResult;
        }

        return RunGated(
            explorerPid,
            () =>
            {
                if (TryReadState(explorerPid, out _))
                {
                    return RebindGated(explorerPid, sessionMappingName, cancellationToken);
                }
                if (IsComponentLoaded(explorerPid))
                {
                    return NotFoundResult;
                }
                // A request cancelled while it waited must not spend the one load.
                cancellationToken.ThrowIfCancellationRequested();
                return load();
            },
            cancellationToken);
    }

    private static int RunGated(uint explorerPid, Func<int> action, CancellationToken cancellationToken)
    {
        using var gate = new Mutex(false, TaskbarXamlResidentRules.BindMutexName(explorerPid));
        try
        {
            var signaled = WaitHandle.WaitAny([gate, cancellationToken.WaitHandle], GateTimeout);
            if (signaled == WaitHandle.WaitTimeout) return TaskbarXamlResidentRules.TimeoutResult;
            if (signaled != 0) throw new OperationCanceledException(cancellationToken);
        }
        catch (AbandonedMutexException abandoned) when (abandoned.MutexIndex is 0 or -1)
        {
            // A host that died mid-handshake left the gate; this caller owns it now.
        }

        try
        {
            // The gate wins when it and the cancellation are signalled together.
            cancellationToken.ThrowIfCancellationRequested();
            return action();
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private static int RebindGated(uint explorerPid, string sessionMappingName, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var mapping = MemoryMappedFile.OpenExisting(
                TaskbarXamlResidentRules.MappingName(explorerPid), MemoryMappedFileRights.ReadWrite);
            using var view = mapping.CreateViewAccessor(
                0, TaskbarXamlResidentRules.MappingSize, MemoryMappedFileAccess.ReadWrite);
            if (!IsPublishedBy(view, explorerPid))
            {
                return NotFoundResult;
            }

            // A component another host has just loaded may still be subscribing.
            while (view.ReadInt32(TaskbarXamlResidentRules.StateOffset) is var state
                && !TaskbarXamlResidentRules.IsAvailable(state))
            {
                if (!TaskbarXamlResidentRules.CanRebind(state) || watch.Elapsed >= SettleTimeout) return NotFoundResult;
                cancellationToken.ThrowIfCancellationRequested();
                Thread.Sleep(AnswerPollDelay);
            }

            // The hand-over has its own time limit, apart from the wait for a settling component.
            watch.Restart();
            using var wake = EventWaitHandle.OpenExisting(TaskbarXamlResidentRules.WakeEventName(explorerPid));

            // A request left by a host that died or gave up keeps its name until the
            // component has answered it; only then is the buffer written again.
            while (view.ReadInt32(TaskbarXamlResidentRules.AcceptedSequenceOffset)
                != view.ReadInt32(TaskbarXamlResidentRules.RequestSequenceOffset))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (watch.Elapsed >= BindTimeout) return TaskbarXamlResidentRules.TimeoutResult;
                wake.Set();
                Thread.Sleep(AnswerPollDelay);
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // The name is complete before the sequence number announces it.
                var name = new char[TaskbarXamlResidentRules.SessionNameCapacity];
                sessionMappingName.CopyTo(0, name, 0, sessionMappingName.Length);
                view.WriteArray(TaskbarXamlResidentRules.SessionNameOffset, name, 0, name.Length);
                Thread.MemoryBarrier();
                // No request is published once the time limit has passed.
                if (watch.Elapsed >= BindTimeout) return TaskbarXamlResidentRules.TimeoutResult;
                var sequence = unchecked(view.ReadInt32(TaskbarXamlResidentRules.RequestSequenceOffset) + 1);
                view.Write(TaskbarXamlResidentRules.RequestSequenceOffset, sequence);
                Thread.MemoryBarrier();
                wake.Set();

                while (view.ReadInt32(TaskbarXamlResidentRules.AcceptedSequenceOffset) != sequence)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (watch.Elapsed >= BindTimeout) return TaskbarXamlResidentRules.TimeoutResult;
                    Thread.Sleep(AnswerPollDelay);
                }

                Thread.MemoryBarrier();
                var result = view.ReadInt32(TaskbarXamlResidentRules.BindResultOffset);
                // The previous host's lease may still be winding down.
                if (result != TaskbarXamlResidentRules.BusyResult || watch.Elapsed >= BindTimeout) return result;
                if (cancellationToken.WaitHandle.WaitOne(BusyRetryDelay)) cancellationToken.ThrowIfCancellationRequested();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or WaitHandleCannotBeOpenedException)
        {
            return NotFoundResult;
        }
    }

    // The component publishes the protocol last; the rest is read only after it was seen.
    private static bool IsPublishedBy(MemoryMappedViewAccessor view, uint explorerPid)
    {
        var protocol = view.ReadInt32(0);
        Thread.MemoryBarrier();
        return TaskbarXamlResidentRules.IsPublishedBy(
            protocol,
            view.ReadUInt32(TaskbarXamlResidentRules.ExplorerOffset),
            explorerPid);
    }

    /// <summary>Reads the state a component published for this Explorer process, if any.</summary>
    private static bool TryReadState(uint explorerPid, out int state)
    {
        state = 0;
        if (explorerPid == 0) return false;
        try
        {
            using var mapping = MemoryMappedFile.OpenExisting(
                TaskbarXamlResidentRules.MappingName(explorerPid), MemoryMappedFileRights.Read);
            using var view = mapping.CreateViewAccessor(
                0, TaskbarXamlResidentRules.MappingSize, MemoryMappedFileAccess.Read);
            if (!IsPublishedBy(view, explorerPid))
            {
                return false;
            }
            state = view.ReadInt32(TaskbarXamlResidentRules.StateOffset);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}

using System.Runtime.InteropServices;
using System.Windows.Interop;
using BingLan.App.Interop;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

internal sealed record EverythingSearchResult(
    bool Available,
    IReadOnlyList<TopBarSearchCandidate> Candidates,
    EverythingSearchStatus Status = EverythingSearchStatus.NotRunning)
{
    internal static EverythingSearchResult Unavailable { get; } = new(false, [], EverythingSearchStatus.NotRunning);
    internal static EverythingSearchResult NotRunning { get; } = Unavailable;
    internal static EverythingSearchResult IpcFailed { get; } = new(false, [], EverythingSearchStatus.IpcFailed);
}

/// <summary>
/// Queries the running local Everything instance over its documented Unicode IPC.
/// Uses the existing window's message loop; no DLL, index, worker loop or process.
/// Protocol: https://www.voidtools.com/support/everything/sdk/ipc/
/// </summary>
internal sealed class EverythingSearchClient : IDisposable
{
    // A launcher shows only 24 results. Add on-demand IPC paging if a full browser
    // is ever required, rather than keeping Everything's full index in this app.
    internal const int MaximumCandidates = LocalFileSearchRules.EverythingMaximumCandidates;
    private const int MaximumReplyBytes = LocalFileSearchRules.EverythingMaximumReplyBytes;
    private const int WmCopyData = 0x004A;
    private const int QueryUnicode = 2;
    private static int _nextReplyId = 0x424C0000;
    private readonly HwndSource _source;
    private TaskCompletionSource<byte[]>? _pending;
    private uint _replyId;
    private bool _disposed;

    internal EverythingSearchClient(HwndSource source)
    {
        _source = source;
        source.AddHook(OnMessage);
    }

    internal static nint FindServerWindow()
    {
        var server = NativeMethods.FindWindowW("EVERYTHING_TASKBAR_NOTIFICATION", null);
        if (server == 0)
        {
            server = NativeMethods.FindWindowW("EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)", null);
        }
        return server;
    }

    internal static bool IsServerWindowPresent() => FindServerWindow() != 0;

    internal async Task<EverythingSearchResult> SearchAsync(string query, CancellationToken cancellationToken, nint? serverWindow = null)
    {
        _source.Dispatcher.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || string.IsNullOrWhiteSpace(query) || query.Length > 256)
        {
            return EverythingSearchResult.NotRunning;
        }
        var server = serverWindow ?? FindServerWindow();
        if (server == 0)
        {
            return EverythingSearchResult.NotRunning;
        }

        _pending?.TrySetCanceled();
        var pending = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = pending;
        _replyId = unchecked((uint)Interlocked.Increment(ref _nextReplyId));
        var request = CreateRequest(_source.Handle, _replyId, query);
        var replyWindow = _source.Handle;
        // At most one request per debounce. Each native send is bounded; stale replies
        // carry a different ID and cannot replace the current query's results.
        _ = Task.Run(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                pending.TrySetCanceled(cancellationToken);
                return;
            }
            if (!SendQuery(server, replyWindow, request))
            {
                pending.TrySetResult([]);
            }
        });
        try
        {
            var response = await pending.Task.WaitAsync(TimeSpan.FromMilliseconds(600), cancellationToken);
            return await Task.Run(() => ParseResponse(response), cancellationToken);
        }
        catch (TimeoutException)
        {
            return EverythingSearchResult.IpcFailed;
        }
        finally
        {
            if (ReferenceEquals(_pending, pending))
            {
                _pending = null;
            }
        }
    }

    internal static byte[] CreateRequest(nint replyWindow, uint replyId, string query) =>
        LocalFileSearchRules.CreateEverythingRequest(unchecked((ulong)replyWindow), replyId, query);

    private static bool SendQuery(nint server, nint replyWindow, byte[] request)
    {
        var pinned = GCHandle.Alloc(request, GCHandleType.Pinned);
        try
        {
            var data = new EverythingNativeMethods.CopyData { Id = QueryUnicode, Length = request.Length, Data = pinned.AddrOfPinnedObject() };
            return EverythingNativeMethods.SendMessageTimeout(server, WmCopyData, replyWindow, ref data,
                TopBarNativeMethods.SmtoAbortIfHung, 150, out var accepted) != 0 && accepted != 0;
        }
        finally
        {
            pinned.Free();
        }
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmCopyData || _pending is not { } pending || lParam == 0)
        {
            return 0;
        }
        var data = Marshal.PtrToStructure<EverythingNativeMethods.CopyData>(lParam);
        if ((nuint)data.Id != _replyId)
        {
            return 0;
        }
        handled = true;
        if (data.Length < 28 || data.Length > MaximumReplyBytes || data.Data == 0)
        {
            pending.TrySetResult([]);
            return 1;
        }
        var bytes = new byte[data.Length];
        Marshal.Copy(data.Data, bytes, 0, bytes.Length);
        pending.TrySetResult(bytes);
        return 1;
    }

    internal static EverythingSearchResult ParseResponse(ReadOnlySpan<byte> bytes)
    {
        var (status, candidates) = LocalFileSearchRules.ParseEverythingResponse(bytes);
        return status == EverythingSearchStatus.Available
            ? new EverythingSearchResult(true, candidates, EverythingSearchStatus.Available)
            : EverythingSearchResult.IpcFailed;
    }

    public void Dispose()
    {
        _disposed = true;
        _pending?.TrySetCanceled();
        _pending = null;
        _source.RemoveHook(OnMessage);
    }

}

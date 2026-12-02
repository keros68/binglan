namespace BingLan.Core.Services;

/// <summary>
/// Runs one companion request under its own timeout while keeping
/// "the caller cancelled" strictly apart from "our own timeout fired".
///
/// Both an expiring linked token and HttpClient.Timeout surface as
/// <see cref="TaskCanceledException"/> (an OperationCanceledException),
/// which callers used to mistake for a user cancellation and swallow
/// silently — one slow source (spotify measured 42.5 s against a 30 s
/// client timeout) then kept an aggregate search from ever finishing.
/// Here, an OperationCanceledException that arrives while the caller's
/// token is NOT cancelled is by definition an internal timeout, so it
/// is rethrown as <see cref="TimeoutException"/> and the caller can
/// treat that one request as failed. A genuine caller cancellation
/// propagates untouched as OperationCanceledException.
/// </summary>
public static class MusicPerSourceRequest
{
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            return await request(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Companion request exceeded its {timeout.TotalSeconds:0}s budget and is treated as timed out.",
                ex);
        }
    }
}

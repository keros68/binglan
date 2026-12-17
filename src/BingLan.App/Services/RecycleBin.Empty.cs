using BingLan.App.Interop;

namespace BingLan.App.Services;

internal enum EmptyRecycleBinResult
{
    Completed,
    Cancelled,
    Failed,
    AlreadyRunning
}

internal static partial class RecycleBin
{
    private static int _emptyInProgress;

    internal static Task<EmptyRecycleBinResult> EmptyAsync() =>
        EmptyAsync(RecycleBinNativeMethods.Empty, RecycleBinNativeMethods.IsKnownEmpty);

    internal static Task<EmptyRecycleBinResult> EmptyAsync(
        Func<nint, string?, uint, int> operation, Func<bool>? isKnownEmpty = null)
    {
        if (Interlocked.CompareExchange(ref _emptyInProgress, 1, 0) != 0)
        {
            return Task.FromResult(EmptyRecycleBinResult.AlreadyRunning);
        }
        var completion = new TaskCompletionSource<EmptyRecycleBinResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            EmptyRecycleBinResult result;
            try
            {
                // The Dock can be recreated on another thread while the dialog is open.
                // Let Windows own the dialog and retain its confirmation on all drives.
                result = isKnownEmpty?.Invoke() == true ? EmptyRecycleBinResult.Completed : operation(0, null, 0) switch
                {
                    >= 0 => EmptyRecycleBinResult.Completed,
                    // Another process may empty the bin between the query and the command.
                    unchecked((int)0x8000FFFF) when isKnownEmpty?.Invoke() == true => EmptyRecycleBinResult.Completed,
                    unchecked((int)0x800704C7) or unchecked((int)0x80004004) or unchecked((int)0x80270000)
                        => EmptyRecycleBinResult.Cancelled,
                    _ => EmptyRecycleBinResult.Failed
                };
            }
            catch (Exception)
            {
                result = EmptyRecycleBinResult.Failed;
            }
            finally
            {
                Volatile.Write(ref _emptyInProgress, 0);
            }
            completion.SetResult(result);
        }) { IsBackground = true, Name = "BingLan.EmptyRecycleBin" };
        try
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch
        {
            Volatile.Write(ref _emptyInProgress, 0);
            completion.SetResult(EmptyRecycleBinResult.Failed);
        }
        return completion.Task;
    }
}

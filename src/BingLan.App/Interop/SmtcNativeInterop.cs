using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

/// <summary>Playback status values matching Windows SMTC <c>GlobalSystemMediaTransportControlsSessionPlaybackStatus</c>.</summary>
internal enum SmtcPlaybackStatus
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5
}

/// <summary>Basic SMTC media transport commands forwarded to the native bridge.</summary>
internal enum SmtcCommand
{
    TogglePlayPause = 1,
    Next = 2,
    Previous = 3
}

/// <summary>Immutable snapshot of the active Windows SMTC media session (no thumbnail streams).</summary>
internal readonly record struct SmtcMediaSnapshot(
    bool HasSession,
    string AppId,
    string Title,
    string Artist,
    string Album,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset TimelineUpdatedUtc,
    SmtcPlaybackStatus Status)
{
    internal static SmtcMediaSnapshot Empty { get; } = new(
        HasSession: false,
        AppId: string.Empty,
        Title: string.Empty,
        Artist: string.Empty,
        Album: string.Empty,
        Position: TimeSpan.Zero,
        Duration: TimeSpan.Zero,
        TimelineUpdatedUtc: default,
        Status: SmtcPlaybackStatus.Closed);
}

/// <summary>
/// Flat C ABI wrapper over the event-driven C++/WinRT SMTC bridge hosted in <c>BingLan.Composition.dll</c>.
/// </summary>
internal static unsafe class SmtcNativeInterop
{
    private const int TextBufferChars = 256;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void NativeSmtcChangedCallback(nint context);

    // Static GC-rooted thunk passed to native BingLanSmtc_Start so the function pointer
    // can never be collected while the native MTA worker thread is alive.
    private static readonly NativeSmtcChangedCallback PinnedNativeThunk = DispatchNativeChanged;
    private static Action? _managedChangedHandler;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeSmtcSnapshot
    {
        public uint StructSize;
        public int HasSession;
        public int PlaybackStatus;
        public int Reserved;
        public long PositionMs;
        public long DurationMs;
        public long TimelineUpdatedUtcMs;
        public fixed char Title[TextBufferChars];
        public fixed char Artist[TextBufferChars];
        public fixed char Album[TextBufferChars];
        public fixed char AppId[TextBufferChars];
    }

    internal static int NativeSnapshotSize => sizeof(NativeSmtcSnapshot);

    private static void DispatchNativeChanged(nint _)
    {
        Volatile.Read(ref _managedChangedHandler)?.Invoke();
    }

    internal static bool Start(Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        Volatile.Write(ref _managedChangedHandler, onChanged);
        try
        {
            if (BingLanSmtc_Start(PinnedNativeThunk, 0) >= 0)
            {
                return true;
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        Volatile.Write(ref _managedChangedHandler, null);
        return false;
    }

    internal static bool TryGetSnapshot(out SmtcMediaSnapshot snapshot)
    {
        snapshot = SmtcMediaSnapshot.Empty;
        try
        {
            NativeSmtcSnapshot raw = default;
            raw.StructSize = (uint)sizeof(NativeSmtcSnapshot);
            if (BingLanSmtc_GetSnapshot(ref raw) < 0)
            {
                return false;
            }

            if (raw.HasSession == 0)
            {
                snapshot = SmtcMediaSnapshot.Empty;
                return true;
            }

            var status = Enum.IsDefined((SmtcPlaybackStatus)raw.PlaybackStatus)
                ? (SmtcPlaybackStatus)raw.PlaybackStatus
                : SmtcPlaybackStatus.Closed;
            var position = TimeSpan.FromMilliseconds(Math.Max(0L, raw.PositionMs));
            var duration = TimeSpan.FromMilliseconds(Math.Max(0L, raw.DurationMs));
            var updatedUtc = raw.TimelineUpdatedUtcMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(raw.TimelineUpdatedUtcMs)
                : DateTimeOffset.UtcNow;

            snapshot = new SmtcMediaSnapshot(
                HasSession: true,
                AppId: ReadFixedString(raw.AppId, TextBufferChars),
                Title: ReadFixedString(raw.Title, TextBufferChars),
                Artist: ReadFixedString(raw.Artist, TextBufferChars),
                Album: ReadFixedString(raw.Album, TextBufferChars),
                Position: position,
                Duration: duration,
                TimelineUpdatedUtc: updatedUtc,
                Status: status);
            return true;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or ArgumentOutOfRangeException)
        {
            snapshot = SmtcMediaSnapshot.Empty;
            return false;
        }
    }

    internal static bool SendCommand(SmtcCommand command)
    {
        try
        {
            return BingLanSmtc_SendCommand((int)command) == 0;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    internal static void Shutdown()
    {
        try
        {
            BingLanSmtc_Shutdown();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        finally
        {
            // Native worker thread has already joined before returning; safe to detach handler now.
            Volatile.Write(ref _managedChangedHandler, null);
        }
    }

    private static string ReadFixedString(char* buffer, int maxLength)
    {
        var length = 0;
        while (length < maxLength && buffer[length] != '\0')
        {
            length++;
        }

        return length == 0 ? string.Empty : new string(buffer, 0, length);
    }

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanSmtc_Start(NativeSmtcChangedCallback callback, nint context);

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanSmtc_GetSnapshot(ref NativeSmtcSnapshot outSnapshot);

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern int BingLanSmtc_SendCommand(int command);

    [DllImport("BingLan.Composition.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern void BingLanSmtc_Shutdown();
}

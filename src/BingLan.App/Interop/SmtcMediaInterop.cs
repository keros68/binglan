using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace BingLan.App.Interop;

/// <summary>Which way the current media session is heading.</summary>
internal enum SmtcPlaybackStatus
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5,
}

/// <summary>One reading of the current media session.</summary>
/// <param name="AppId">The source application, e.g. <c>Chrome</c>.</param>
/// <param name="Title">Track title as the player reports it (may carry version tags).</param>
/// <param name="Artist">Track artist, empty when the player does not report one.</param>
/// <param name="Album">Album title, empty when unknown.</param>
/// <param name="Position">Timeline position at <paramref name="LastUpdatedTime"/>.</param>
/// <param name="Duration">Total length, <see cref="TimeSpan.Zero"/> when unknown.</param>
/// <param name="LastUpdatedTime">When the player last pushed the timeline to the shell.</param>
/// <param name="Status">Playback state at the time of the reading.</param>
internal readonly record struct SmtcSessionSnapshot(
    string AppId,
    string Title,
    string Artist,
    string Album,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset LastUpdatedTime,
    SmtcPlaybackStatus Status)
{
    /// <summary>
    /// Position extrapolated from the last timeline push. Players only republish the
    /// timeline on start, pause and seek, so the raw value is usually stale; while paused
    /// the raw value is already exact and must not be advanced.
    /// </summary>
    public TimeSpan EffectivePosition
    {
        get
        {
            if (Status != SmtcPlaybackStatus.Playing)
            {
                return Position;
            }

            var drifted = DateTimeOffset.UtcNow - LastUpdatedTime;
            if (drifted < TimeSpan.Zero)
            {
                return Position;
            }

            var position = Position + drifted;
            return Duration > TimeSpan.Zero && position > Duration ? Duration : position;
        }
    }
}

/// <summary>
/// Reads the Windows media session that drives the bar's lyric line.
/// </summary>
/// <remarks>
/// The shell exposes this only through WinRT, which the project deliberately does not
/// reference as a managed projection. Everything here is therefore hand-written ABI:
/// activate through <c>RoGetActivationFactory</c>, reach the interfaces by IID, wait on
/// <c>IAsyncOperation</c> through its vtable, and read HSTRINGs through
/// <c>WindowsGetStringRawBuffer</c>. The calls block, so they must run off the UI thread;
/// every failure collapses to <c>null</c> instead of throwing, because a session that closes
/// mid-read is an ordinary event rather than an error.
/// </remarks>
internal static unsafe class SmtcMediaInterop
{
    private const string ManagerClassName = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";

    /// <summary>Milliseconds to wait for a single async WinRT call.</summary>
    private const int AsyncTimeoutMilliseconds = 4000;

    /// <summary>Vtable slot of <c>IAsyncInfo::get_Status</c> (IUnknown + IInspectable + Id).</summary>
    private const int AsyncStatusSlot = 7;

    /// <summary>Vtable slot of <c>IAsyncOperation&lt;T&gt;::GetResults</c>.</summary>
    private const int AsyncGetResultsSlot = 8;

    private const int AsyncStarted = 0;
    private const int AsyncCompleted = 1;

    private static readonly Guid StaticsIid = new("2050c4ee-11a0-57de-aed7-c97c70338245");

    /// <summary>IID of <c>Windows.Foundation.IAsyncInfo</c>, shared by every async result.</summary>
    private static readonly Guid AsyncInfoIid = new("00000036-0000-0000-c000-000000000046");

    /// <summary>
    /// Reads the current session once, or returns <c>null</c> when nothing is playing or the
    /// player does not publish a session.
    /// </summary>
    internal static SmtcSessionSnapshot? TryReadCurrentSession()
    {
        var managerPointer = RequestManager();
        if (managerPointer == 0)
        {
            return null;
        }

        nint sessionPointer = 0;
        nint playbackPointer = 0;
        nint timelinePointer = 0;
        nint appIdString = 0;
        nint titleString = 0;
        nint artistString = 0;
        nint albumString = 0;
        try
        {
            var manager = (IGlobalSystemMediaTransportControlsSessionManager)Marshal.GetObjectForIUnknown(managerPointer);
            if (manager.GetCurrentSession(out sessionPointer) < 0 || sessionPointer == 0)
            {
                return null;
            }

            var session = (IGlobalSystemMediaTransportControlsSession)Marshal.GetObjectForIUnknown(sessionPointer);
            if (session.SourceAppUserModelId(out appIdString) < 0)
            {
                return null;
            }

            var appId = ReadHString(appIdString) ?? string.Empty;

            var status = SmtcPlaybackStatus.Closed;
            if (session.GetPlaybackInfo(out playbackPointer) >= 0 && playbackPointer != 0)
            {
                var playback = (IGlobalSystemMediaTransportControlsSessionPlaybackInfo)Marshal.GetObjectForIUnknown(playbackPointer);
                if (playback.PlaybackStatus(out var rawStatus) >= 0)
                {
                    status = (SmtcPlaybackStatus)rawStatus;
                }
            }

            var position = TimeSpan.Zero;
            var duration = TimeSpan.Zero;
            var lastUpdated = DateTimeOffset.UtcNow;
            if (session.GetTimelineProperties(out timelinePointer) >= 0 && timelinePointer != 0)
            {
                var timeline = (IGlobalSystemMediaTransportControlsSessionTimelineProperties)Marshal.GetObjectForIUnknown(timelinePointer);
                if (timeline.Position(out var positionTicks) >= 0)
                {
                    position = TicksToTimeSpan(positionTicks);
                }

                if (timeline.EndTime(out var endTicks) >= 0)
                {
                    duration = TicksToTimeSpan(endTicks);
                }

                if (timeline.LastUpdatedTime(out var fileTimeTicks) >= 0)
                {
                    lastUpdated = FileTimeToDateTimeOffset(fileTimeTicks);
                }
            }

            var title = string.Empty;
            var artist = string.Empty;
            var album = string.Empty;
            if (session.TryGetMediaPropertiesAsync(out var propertiesOperation) >= 0)
            {
                var propertiesPointer = AwaitAsyncOperation(propertiesOperation);
                Release(propertiesOperation);
                if (propertiesPointer != 0)
                {
                    try
                    {
                        var properties = (IGlobalSystemMediaTransportControlsSessionMediaProperties)Marshal.GetObjectForIUnknown(propertiesPointer);
                        if (properties.Title(out titleString) >= 0)
                        {
                            title = ReadHString(titleString) ?? string.Empty;
                        }

                        if (properties.Artist(out artistString) >= 0)
                        {
                            artist = ReadHString(artistString) ?? string.Empty;
                        }

                        if (properties.AlbumTitle(out albumString) >= 0)
                        {
                            album = ReadHString(albumString) ?? string.Empty;
                        }
                    }
                    finally
                    {
                        Release(propertiesPointer);
                    }
                }
            }

            return new SmtcSessionSnapshot(appId, title, artist, album, position, duration, lastUpdated, status);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            DeleteHString(appIdString);
            DeleteHString(titleString);
            DeleteHString(artistString);
            DeleteHString(albumString);
            Release(sessionPointer);
            Release(timelinePointer);
            Release(playbackPointer);
            Release(managerPointer);
        }
    }

    /// <summary>Activates the manager class and waits for <c>RequestAsync</c>, or returns 0.</summary>
    private static nint RequestManager()
    {
        nint factoryPointer = 0;
        nint classId = 0;
        nint operationPointer = 0;
        try
        {
            if (WindowsCreateString(ManagerClassName, out classId) < 0 || classId == 0)
            {
                return 0;
            }

            if (RoGetActivationFactory(classId, StaticsIid, out factoryPointer) < 0 || factoryPointer == 0)
            {
                return 0;
            }

            var statics = (IGlobalSystemMediaTransportControlsSessionManagerStatics)Marshal.GetObjectForIUnknown(factoryPointer);
            if (statics.RequestAsync(out operationPointer) < 0 || operationPointer == 0)
            {
                return 0;
            }

            return AwaitAsyncOperation(operationPointer);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or NotSupportedException)
        {
            return 0;
        }
        finally
        {
            DeleteHString(classId);
            Release(factoryPointer);
            Release(operationPointer);
        }
    }

    /// <summary>
    /// Waits for an <c>IAsyncOperation&lt;T&gt;</c> and returns its result, or 0. The pointer
    /// already is the typed async interface, and the vtable layout is the same for every
    /// <c>T</c>, so <c>GetResults</c> is reached at a fixed slot.
    /// </summary>
    private static nint AwaitAsyncOperation(nint operationPointer)
    {
        if (operationPointer == 0)
        {
            return 0;
        }

        var status = ReadAsyncStatus(operationPointer);
        var deadline = Environment.TickCount64 + AsyncTimeoutMilliseconds;
        while (status == AsyncStarted && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(8);
            status = ReadAsyncStatus(operationPointer);
        }

        if (status != AsyncCompleted)
        {
            return 0;
        }

        nint result = 0;
        var vtable = *(nint**)operationPointer;
        var getResults = (delegate* unmanaged[Stdcall]<nint, nint*, int>)vtable[AsyncGetResultsSlot];
        return getResults(operationPointer, &result) < 0 ? 0 : result;
    }

    /// <summary>
    /// Reads <c>IAsyncInfo::get_Status</c>. The async interface keeps <c>IAsyncInfo</c> as a
    /// separate interface rather than extending it, so the operation has to be queried for
    /// it before the status slot can be reached.
    /// </summary>
    private static int ReadAsyncStatus(nint operationPointer)
    {
        if (Marshal.QueryInterface(operationPointer, in AsyncInfoIid, out var asyncInfo) < 0 || asyncInfo == 0)
        {
            return 3;
        }

        try
        {
            var vtable = *(nint**)asyncInfo;
            var getStatus = (delegate* unmanaged[Stdcall]<nint, int*, int>)vtable[AsyncStatusSlot];
            var status = 3;
            return getStatus(asyncInfo, &status) < 0 ? 3 : status;
        }
        finally
        {
            Marshal.Release(asyncInfo);
        }
    }

    private static TimeSpan TicksToTimeSpan(long ticks) => TimeSpan.FromTicks(Math.Max(0, ticks));

    private static DateTimeOffset FileTimeToDateTimeOffset(long fileTimeTicks)
    {
        if (fileTimeTicks <= 0)
        {
            return DateTimeOffset.UtcNow;
        }

        try
        {
            return new DateTimeOffset(DateTime.FromFileTimeUtc(fileTimeTicks));
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTimeOffset.UtcNow;
        }
    }

    private static int WindowsCreateString(string value, out nint handle)
        => NativeWindowsCreateString(value, value.Length, out handle);

    private static string? ReadHString(nint handle)
    {
        if (handle == 0)
        {
            return null;
        }

        var buffer = WindowsGetStringRawBuffer(handle, out var length);
        return buffer == 0 || length == 0 ? string.Empty : Marshal.PtrToStringUni(buffer, (int)length);
    }

    private static void DeleteHString(nint handle)
    {
        if (handle != 0)
        {
            WindowsDeleteString(handle);
        }
    }

    private static void Release(nint pointer)
    {
        if (pointer != 0)
        {
            Marshal.Release(pointer);
        }
    }

    [DllImport("combase.dll", EntryPoint = "WindowsCreateString", CharSet = CharSet.Unicode)]
    private static extern int NativeWindowsCreateString(string sourceString, int length, out nint hstring);

    [DllImport("combase.dll", EntryPoint = "WindowsDeleteString")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", EntryPoint = "WindowsGetStringRawBuffer")]
    private static extern nint WindowsGetStringRawBuffer(nint hstring, out uint length);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(nint activatableClassId, in Guid iid, out nint factory);

    // ---------------------------------------------------------------- WinRT interfaces

    [ComImport]
    [Guid("2050c4ee-11a0-57de-aed7-c97c70338245")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalSystemMediaTransportControlsSessionManagerStatics
    {
        void GetIids(out uint iidCount, out nint iids);

        void GetRuntimeClassName(out nint className);

        void GetTrustLevel(out int trustLevel);

        [PreserveSig]
        int RequestAsync(out nint operation);
    }

    [ComImport]
    [Guid("cace8eac-e86e-504a-ab31-5ff8ff1bce49")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalSystemMediaTransportControlsSessionManager
    {
        void GetIids(out uint iidCount, out nint iids);

        void GetRuntimeClassName(out nint className);

        void GetTrustLevel(out int trustLevel);

        [PreserveSig]
        int GetCurrentSession(out nint session);

        [PreserveSig]
        int GetSessions(out nint sessions);
    }

    [ComImport]
    [Guid("7148c835-9b14-5ae2-ab85-dc9b1c14e1a8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalSystemMediaTransportControlsSession
    {
        void GetIids(out uint iidCount, out nint iids);

        void GetRuntimeClassName(out nint className);

        void GetTrustLevel(out int trustLevel);

        [PreserveSig]
        int SourceAppUserModelId(out nint appId);

        [PreserveSig]
        int TryGetMediaPropertiesAsync(out nint operation);

        [PreserveSig]
        int GetTimelineProperties(out nint timeline);

        [PreserveSig]
        int GetPlaybackInfo(out nint playbackInfo);
    }

    [ComImport]
    [Guid("68856cf6-adb4-54b2-ac16-05837907acb6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalSystemMediaTransportControlsSessionMediaProperties
    {
        void GetIids(out uint iidCount, out nint iids);

        void GetRuntimeClassName(out nint className);

        void GetTrustLevel(out int trustLevel);

        [PreserveSig]
        int Title(out nint title);

        [PreserveSig]
        int Subtitle(out nint subtitle);

        [PreserveSig]
        int AlbumArtist(out nint albumArtist);

        [PreserveSig]
        int Artist(out nint artist);

        [PreserveSig]
        int AlbumTitle(out nint albumTitle);
    }

    [ComImport]
    [Guid("ede34136-6f25-588d-8ecf-ea5b6735aaa5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalSystemMediaTransportControlsSessionTimelineProperties
    {
        void GetIids(out uint iidCount, out nint iids);

        void GetRuntimeClassName(out nint className);

        void GetTrustLevel(out int trustLevel);

        [PreserveSig]
        int StartTime(out long ticks);

        [PreserveSig]
        int EndTime(out long ticks);

        [PreserveSig]
        int MinSeekTime(out long ticks);

        [PreserveSig]
        int MaxSeekTime(out long ticks);

        [PreserveSig]
        int Position(out long ticks);

        [PreserveSig]
        int LastUpdatedTime(out long fileTimeTicks);
    }

    [ComImport]
    [Guid("94b4b6cf-e8ba-51ad-87a7-c10ade106127")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGlobalSystemMediaTransportControlsSessionPlaybackInfo
    {
        void GetIids(out uint iidCount, out nint iids);

        void GetRuntimeClassName(out nint className);

        void GetTrustLevel(out int trustLevel);

        [PreserveSig]
        int Controls(out nint controls);

        [PreserveSig]
        int PlaybackStatus(out int status);
    }
}

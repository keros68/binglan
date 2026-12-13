using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BingLan.App.Interop;

internal static class DisplaySession
{
    private const uint CurrentSession = uint.MaxValue;
    private const int ClientProtocolType = 16;

    internal static bool IsRemote()
    {
        nint buffer = 0;
        try
        {
            if (WTSQuerySessionInformationW(0, CurrentSession, ClientProtocolType, out buffer, out var bytes)
                && buffer != 0 && bytes >= sizeof(ushort))
            {
                // The console protocol is zero; RDP and other remote protocols are nonzero.
                return Marshal.ReadInt16(buffer) != 0;
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Keep the existing system-metric fallback when WTS is unavailable.
        }
        finally
        {
            if (buffer != 0)
            {
                WTSFreeMemory(buffer);
            }
        }

        return TaskbarNativeMethods.GetSystemMetrics(TaskbarNativeMethods.SmRemoteSession) != 0;
    }

    internal static bool IsConnecting(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect;

    internal static bool IsDisconnecting(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect;

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(
        nint server, uint sessionId, int informationClass, out nint buffer, out uint bytesReturned);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(nint memory);
}

using System.Runtime.InteropServices;
using BingLan.Core.Models;

namespace BingLan.App.Interop;

/// <summary>
/// Queries Windows shell user notification state (<c>SHQueryUserNotificationState</c> in
/// <c>shell32.dll</c>) so optional temporary desktop alerts stay suppressed during full-screen D3D
/// sessions, presentation mode, Focus Assist / Do Not Disturb (<c>QUNS_QUIET_TIME</c>), or busy states.
/// </summary>
internal static class UserNotificationStateInterop
{
    private const int SOk = 0;

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHQueryUserNotificationState(out int pquns);

    /// <summary>
    /// Reads the current <see cref="UserNotificationState"/> from the Windows shell, or returns
    /// <see cref="UserNotificationState.Unknown"/> when unavailable.
    /// </summary>
    internal static UserNotificationState Query()
    {
        try
        {
            if (SHQueryUserNotificationState(out var raw) == SOk
                && Enum.IsDefined(typeof(UserNotificationState), raw))
            {
                return (UserNotificationState)raw;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
        }

        return UserNotificationState.Unknown;
    }
}

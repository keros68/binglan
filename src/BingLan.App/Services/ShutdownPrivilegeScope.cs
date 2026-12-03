using System.Runtime.InteropServices;

namespace BingLan.App.Services;

/// <summary>
/// Temporarily enables <c>SeShutdownPrivilege</c> on the current process token, captures the
/// prior privilege state via <c>AdjustTokenPrivileges</c>, checks <c>ERROR_NOT_ALL_ASSIGNED</c> (1300),
/// and restores the previous privilege state when disposed.
/// </summary>
internal sealed class ShutdownPrivilegeScope : IDisposable
{
    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;

    /// <summary>
    /// Shared process-wide serialization gate for native power and scheduled-shutdown operations.
    /// Prevents concurrent Win32 power calls and interleaving of process-token privilege scopes.
    /// </summary>
    internal static SemaphoreSlim SharedOperationGate { get; } = new(1, 1);

    private nint _tokenHandle;
    private TokenPrivileges _previousState;
    private bool _shouldRestore;
    private bool _disposed;

    private ShutdownPrivilegeScope(nint tokenHandle, TokenPrivileges previousState, bool shouldRestore, int errorCode)
    {
        _tokenHandle = tokenHandle;
        _previousState = previousState;
        _shouldRestore = shouldRestore;
        ErrorCode = errorCode;
        IsAcquired = errorCode == 0 && tokenHandle != 0;
    }

    internal bool IsAcquired { get; }

    internal int ErrorCode { get; }

    internal static ShutdownPrivilegeScope Acquire()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            return new ShutdownPrivilegeScope(0, default, shouldRestore: false, Marshal.GetLastWin32Error());
        }

        if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var luid))
        {
            var error = Marshal.GetLastWin32Error();
            CloseHandle(token);
            return new ShutdownPrivilegeScope(0, default, shouldRestore: false, error);
        }

        var newState = new TokenPrivileges
        {
            PrivilegeCount = 1,
            Luid = luid,
            Attributes = SePrivilegeEnabled
        };

        var bufferLength = (uint)Marshal.SizeOf<TokenPrivileges>();
        if (!AdjustTokenPrivileges(
                token,
                disableAllPrivileges: false,
                ref newState,
                bufferLength,
                out var previousState,
                out _))
        {
            var error = Marshal.GetLastWin32Error();
            CloseHandle(token);
            return new ShutdownPrivilegeScope(0, default, shouldRestore: false, error);
        }

        // AdjustTokenPrivileges returns true even when the privilege is absent from the token;
        // GetLastWin32Error() reports ERROR_NOT_ALL_ASSIGNED (1300) in that case.
        var lastError = Marshal.GetLastWin32Error();
        if (lastError != 0)
        {
            if (previousState.PrivilegeCount > 0)
            {
                _ = AdjustTokenPrivileges(token, disableAllPrivileges: false, ref previousState, 0, nint.Zero, nint.Zero);
            }
            CloseHandle(token);
            return new ShutdownPrivilegeScope(0, default, shouldRestore: false, lastError);
        }

        return new ShutdownPrivilegeScope(
            token,
            previousState,
            shouldRestore: previousState.PrivilegeCount > 0,
            errorCode: 0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        var token = _tokenHandle;
        _tokenHandle = 0;
        if (token == 0)
        {
            return;
        }

        try
        {
            if (_shouldRestore && _previousState.PrivilegeCount > 0)
            {
                _ = AdjustTokenPrivileges(token, disableAllPrivileges: false, ref _previousState, 0, nint.Zero, nint.Zero);
            }
        }
        finally
        {
            _shouldRestore = false;
            _ = CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        internal uint LowPart;
        internal int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        internal uint PrivilegeCount;
        internal Luid Luid;
        internal uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        nint tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        out TokenPrivileges previousState,
        out uint returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        nint tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        uint bufferLength,
        nint previousState,
        nint returnLength);
}

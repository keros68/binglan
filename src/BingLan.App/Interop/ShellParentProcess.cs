using System.Runtime.InteropServices;
using System.Text;

namespace BingLan.App.Interop;

/// <summary>
/// Queries the current process's RedirectionGuard mitigation policy and starts a replacement
/// process with the desktop shell (Explorer) as its parent so the new process does not inherit
/// RedirectionGuard.
/// </summary>
internal static class ShellParentProcess
{
    private const int ProcessRedirectionTrustPolicy = 16;
    private const uint EnforceRedirectionTrustFlag = 0x1;
    private const uint ProcessCreateProcess = 0x0080;
    private const nuint ProcThreadAttributeParentProcess = 0x00020000;
    private const uint ExtendedStartupInfoPresent = 0x00080000;

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoW
    {
        internal uint Size;
        internal nint Reserved;
        internal nint Desktop;
        internal nint Title;
        internal uint X;
        internal uint Y;
        internal uint XSize;
        internal uint YSize;
        internal uint XCountChars;
        internal uint YCountChars;
        internal uint FillAttribute;
        internal uint Flags;
        internal ushort ShowWindow;
        internal ushort Reserved2Count;
        internal nint Reserved2;
        internal nint StdInput;
        internal nint StdOutput;
        internal nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoExW
    {
        internal StartupInfoW StartupInfo;
        internal nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        internal nint Process;
        internal nint Thread;
        internal uint ProcessId;
        internal uint ThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMitigationPolicy(
        nint process,
        int mitigationPolicy,
        out uint policyFlags,
        nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        nint attributeList,
        uint attributeCount,
        uint flags,
        ref nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        nint attributeList,
        uint flags,
        nuint attribute,
        nint value,
        nuint size,
        nint previousValue,
        nint returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint attributeList);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? applicationName,
        StringBuilder commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string? currentDirectory,
        ref StartupInfoExW startupInfo,
        out ProcessInformation processInformation);

    internal static bool IsRedirectionTrustEnforced()
    {
        try
        {
            return GetProcessMitigationPolicy(
                    GetCurrentProcess(),
                    ProcessRedirectionTrustPolicy,
                    out var flags,
                    (nuint)sizeof(uint))
                && (flags & EnforceRedirectionTrustFlag) != 0;
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    internal static bool TryStartWithShellParent(
        string executablePath,
        string commandLine,
        string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || string.IsNullOrWhiteSpace(commandLine))
        {
            return false;
        }

        nint parentProcess = 0;
        nint parentHandleBuffer = 0;
        nint attributeList = 0;
        var attributeListInitialized = false;
        try
        {
            var shellWindow = DockNativeMethods.GetShellWindow();
            if (shellWindow == 0)
            {
                return false;
            }

            _ = DockNativeMethods.GetWindowThreadProcessId(shellWindow, out var shellProcessId);
            if (shellProcessId == 0 || shellProcessId == (uint)Environment.ProcessId)
            {
                return false;
            }

            parentProcess = DockNativeMethods.OpenProcess(ProcessCreateProcess, false, shellProcessId);
            if (parentProcess == 0)
            {
                return false;
            }

            nuint attributeListSize = 0;
            _ = InitializeProcThreadAttributeList(0, 1, 0, ref attributeListSize);
            if (attributeListSize == 0 || attributeListSize > int.MaxValue)
            {
                return false;
            }

            attributeList = Marshal.AllocHGlobal((nint)attributeListSize);
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize))
            {
                return false;
            }
            attributeListInitialized = true;

            parentHandleBuffer = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(parentHandleBuffer, parentProcess);
            if (!UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    ProcThreadAttributeParentProcess,
                    parentHandleBuffer,
                    (nuint)IntPtr.Size,
                    0,
                    0))
            {
                return false;
            }

            var startupInfo = new StartupInfoExW
            {
                StartupInfo = new StartupInfoW
                {
                    Size = (uint)Marshal.SizeOf<StartupInfoExW>()
                },
                AttributeList = attributeList
            };

            var commandLineBuffer = new StringBuilder(commandLine, commandLine.Length + 1);
            var currentDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory;
            if (!CreateProcessW(
                    executablePath,
                    commandLineBuffer,
                    0,
                    0,
                    false,
                    ExtendedStartupInfoPresent,
                    0,
                    currentDirectory,
                    ref startupInfo,
                    out var processInfo))
            {
                return false;
            }

            if (processInfo.Thread != 0)
            {
                DockNativeMethods.CloseHandle(processInfo.Thread);
            }
            if (processInfo.Process != 0)
            {
                DockNativeMethods.CloseHandle(processInfo.Process);
            }
            return true;
        }
        catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException or OutOfMemoryException)
        {
            return false;
        }
        finally
        {
            if (attributeListInitialized)
            {
                DeleteProcThreadAttributeList(attributeList);
            }
            if (attributeList != 0)
            {
                Marshal.FreeHGlobal(attributeList);
            }
            if (parentHandleBuffer != 0)
            {
                Marshal.FreeHGlobal(parentHandleBuffer);
            }
            if (parentProcess != 0)
            {
                DockNativeMethods.CloseHandle(parentProcess);
            }
        }
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BingLan.App.Interop;

/// <summary>Invokes the original shortcut's default Windows shell action on a background STA.</summary>
internal static class ShortcutDefaultAction
{
    private const uint SeeMaskInvokeIdList = 0x0000000C;
    private const uint SeeMaskNoAsync = 0x00000100;
    private const uint SeeMaskFlagNoUi = 0x00000400;
    private const uint CoInitApartmentThreaded = 0x2;
    private const uint CoInitDisableOle1Dde = 0x4;
    internal sealed class PendingException(string message) : InvalidOperationException(message) { }

    private const int MaximumConcurrentOperations = 2;
    private static readonly object OperationsGate = new();
    private static readonly HashSet<string> ActivePaths = new(StringComparer.OrdinalIgnoreCase);

    internal static Task<Exception?> OpenAsync(string path, string workingDirectory, ProcessWindowStyle windowStyle) =>
        OpenAsync(path, workingDirectory, windowStyle, ExecuteRequest, thread => thread.Start());

    internal static Task<Exception?> OpenAsync(
        string path,
        string workingDirectory,
        ProcessWindowStyle windowStyle,
        Func<ShellExecuteInfo, Exception?> execute,
        Action<Thread> startThread)
    {
        var completion = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string key;
        try { key = System.IO.Path.GetFullPath(path); }
        catch (Exception exception) { return Task.FromResult<Exception?>(exception); }
        lock (OperationsGate)
        {
            // Shell handlers can wait indefinitely. Keep at most two native operations,
            // with no pending queue; reconsider this limit only with measured saturation.
            if (ActivePaths.Contains(key))
                return Task.FromResult<Exception?>(new PendingException("此快捷方式正在打开，请稍候"));
            if (ActivePaths.Count >= MaximumConcurrentOperations)
                return Task.FromResult<Exception?>(new PendingException("正在等待 Windows 响应其他快捷方式。如果长时间无响应，可重启冰蓝后再试。"));
            ActivePaths.Add(key);
        }
        try
        {
            var thread = new Thread(() =>
            {
                Exception? failure;
                try { failure = execute(CreateRequest(path, workingDirectory, windowStyle)); }
                catch (Exception exception) { failure = exception; }
                finally
                {
                    lock (OperationsGate) { ActivePaths.Remove(key); }
                }
                completion.TrySetResult(failure);
            })
            {
                IsBackground = true,
                Name = "BingLan.ShortcutDefaultAction"
            };
            thread.SetApartmentState(ApartmentState.STA);
            startThread(thread);
        }
        catch (Exception exception)
        {
            lock (OperationsGate) { ActivePaths.Remove(key); }
            completion.TrySetResult(exception);
        }
        return completion.Task;
    }

    private static Exception? ExecuteRequest(ShellExecuteInfo info)
    {
        var result = CoInitializeEx(0, CoInitApartmentThreaded | CoInitDisableOle1Dde);
        if (result < 0) return new COMException("无法初始化 Windows 快捷方式操作", result);
        try
        {
            // The original .lnk owns its arguments, elevation metadata and target type.
            if (ShellExecuteExW(ref info)) return null;
            var error = Marshal.GetLastWin32Error();
            return error == 0
                ? new InvalidOperationException("Windows 未能打开此快捷方式")
                : new Win32Exception(error);
        }
        finally { CoUninitialize(); }
    }

    internal static ShellExecuteInfo CreateRequest(string path, string workingDirectory, ProcessWindowStyle windowStyle) => new()
    {
        Size = (uint)Marshal.SizeOf<ShellExecuteInfo>(),
        Mask = SeeMaskInvokeIdList | SeeMaskNoAsync | SeeMaskFlagNoUi,
        File = path,
        Directory = string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory,
        Show = windowStyle switch
        {
            ProcessWindowStyle.Hidden => 0,
            ProcessWindowStyle.Minimized => 2,
            ProcessWindowStyle.Maximized => 3,
            _ => 1
        }
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ShellExecuteInfo
    {
        internal uint Size;
        internal uint Mask;
        internal nint Window;
        internal string? Verb;
        internal string? File;
        internal string? Parameters;
        internal string? Directory;
        internal int Show;
        internal nint Instance;
        internal nint IdList;
        internal string? Class;
        internal nint ClassKey;
        internal uint HotKey;
        internal nint IconOrMonitor;
        internal nint Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

internal enum ElevatedHelperStartStatus
{
    Started = 0,
    UserCancelled = 1,
    DeclinedThisSession = 2,
    HelperMissing = 3,
    Failed = 4
}

internal sealed record ElevatedHelperCallResult(
    bool Succeeded,
    bool CommunicationFailed,
    uint Win32Error,
    bool IsMinimizedAfter,
    nint ForegroundAfter);

/// <summary>
/// Manages the optional on-demand elevated window helper process used to restore, focus,
/// or minimize higher-integrity windows that UIPI blocks from standard-privilege Dock calls.
/// The helper has no window, tray icon, or startup entry and exits automatically when BingLan exits.
/// </summary>
internal sealed class ElevatedWindowHelperClient : IDisposable
{
    private const int ErrorCancelled = 1223;
    private const int HandshakeAttempts = 20;
    private const int HandshakeDelayMs = 125;
    private const int ConnectTimeoutMs = 1200;
    private const int ShutdownTimeoutMs = 300;

    private const uint CmdPing = 1u;
    private const uint CmdRestoreAndFocus = 2u;
    private const uint CmdMinimize = 3u;
    private const uint CmdShutdown = 4u;

    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly object _stateGate = new();
    private Process? _helperProcess;
    private int _helperPid;
    private string? _pipeName;
    private long _generation;
    private bool _uacDeclinedThisSession;
    private bool _disposed;

    internal bool IsRunning
    {
        get
        {
            lock (_stateGate)
            {
                return IsProcessAliveLocked();
            }
        }
    }

    internal bool UacDeclinedThisSession
    {
        get
        {
            lock (_stateGate)
            {
                return _uacDeclinedThisSession;
            }
        }
    }

    internal void ResetSessionDecline()
    {
        lock (_stateGate)
        {
            _uacDeclinedThisSession = false;
        }
    }

    internal async Task<ElevatedHelperStartStatus> EnsureStartedAsync(
        bool allowPromptWhenDeclined,
        CancellationToken cancellationToken = default)
    {
        if (Environment.IsPrivilegedProcess)
        {
            return ElevatedHelperStartStatus.Failed;
        }

        if (IsRunning && await TryPingAsync(cancellationToken))
        {
            return ElevatedHelperStartStatus.Started;
        }

        if (!allowPromptWhenDeclined && UacDeclinedThisSession)
        {
            return ElevatedHelperStartStatus.DeclinedThisSession;
        }

        try
        {
            await _startLock.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return ElevatedHelperStartStatus.Failed;
        }

        try
        {
            if (_disposed)
            {
                return ElevatedHelperStartStatus.Failed;
            }

            if (IsRunning && await TryPingAsync(cancellationToken))
            {
                return ElevatedHelperStartStatus.Started;
            }

            if (!allowPromptWhenDeclined && UacDeclinedThisSession)
            {
                return ElevatedHelperStartStatus.DeclinedThisSession;
            }

            ClearDeadProcess();

            long startGeneration;
            lock (_stateGate)
            {
                if (_disposed)
                {
                    return ElevatedHelperStartStatus.Failed;
                }
                startGeneration = _generation;
            }

            var helperPath = ResolveHelperPath();
            if (helperPath is null)
            {
                return ElevatedHelperStartStatus.HelperMissing;
            }

            var pipeName = ElevatedWindowControlRules.BuildPipeName(Environment.ProcessId, Guid.NewGuid());
            Process? started;
            try
            {
                var startInfo = new ProcessStartInfo(helperPath)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = $"--parent-pid {Environment.ProcessId} --pipe {pipeName}",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                started = await Task.Run(() => Process.Start(startInfo), cancellationToken);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                lock (_stateGate)
                {
                    if (_generation == startGeneration)
                    {
                        _uacDeclinedThisSession = true;
                    }
                }
                return ElevatedHelperStartStatus.UserCancelled;
            }
            catch (OperationCanceledException)
            {
                return ElevatedHelperStartStatus.Failed;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"启动管理员窗口辅助程序失败：{ex.Message}");
                return ElevatedHelperStartStatus.Failed;
            }

            if (started is null)
            {
                return ElevatedHelperStartStatus.Failed;
            }

            bool invalidated;
            lock (_stateGate)
            {
                invalidated = _disposed || _generation != startGeneration;
                if (!invalidated)
                {
                    _helperProcess = started;
                    _helperPid = started.Id;
                    _pipeName = pipeName;
                }
            }

            if (invalidated)
            {
                ScheduleBestEffortShutdown(pipeName);
                started.Dispose();
                return ElevatedHelperStartStatus.Failed;
            }

            for (var attempt = 0; attempt < HandshakeAttempts; attempt++)
            {
                bool stillValid;
                lock (_stateGate)
                {
                    stillValid = !_disposed && _generation == startGeneration && IsProcessAliveLocked();
                }
                if (cancellationToken.IsCancellationRequested || !stillValid)
                {
                    break;
                }

                if (await TryPingAsync(cancellationToken))
                {
                    lock (_stateGate)
                    {
                        if (_disposed || _generation != startGeneration)
                        {
                            ScheduleBestEffortShutdown(pipeName);
                            return ElevatedHelperStartStatus.Failed;
                        }
                        _uacDeclinedThisSession = false;
                    }
                    return ElevatedHelperStartStatus.Started;
                }

                try
                {
                    await Task.Delay(HandshakeDelayMs, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            Stop();
            return ElevatedHelperStartStatus.Failed;
        }
        finally
        {
            _startLock.Release();
        }
    }

    internal async Task<ElevatedHelperCallResult> ExecuteAsync(
        ElevatedWindowOperation operation,
        nint windowHandle,
        uint expectedPid,
        CancellationToken cancellationToken = default)
    {
        if (operation == ElevatedWindowOperation.None || windowHandle == 0 || expectedPid == 0)
        {
            return new ElevatedHelperCallResult(false, false, 87, false, 0);
        }

        string? pipeName;
        int helperPid;
        lock (_stateGate)
        {
            if (!IsProcessAliveLocked() || string.IsNullOrWhiteSpace(_pipeName))
            {
                return new ElevatedHelperCallResult(false, true, 0, false, 0);
            }
            pipeName = _pipeName;
            helperPid = _helperPid;
        }

        if (operation == ElevatedWindowOperation.RestoreAndFocus && helperPid > 0)
        {
            _ = DockNativeMethods.AllowSetForegroundWindow((uint)helperPid);
        }

        var request = new HelperRequest
        {
            Magic = ElevatedWindowControlRules.ProtocolMagic,
            Version = ElevatedWindowControlRules.ProtocolVersion,
            Command = operation == ElevatedWindowOperation.Minimize ? CmdMinimize : CmdRestoreAndFocus,
            ExpectedPid = expectedPid,
            Hwnd = unchecked((ulong)(long)windowHandle)
        };

        var response = await SendRequestAsync(pipeName, request, ConnectTimeoutMs, cancellationToken);
        if (response is not { } valid)
        {
            ClearDeadProcess();
            return new ElevatedHelperCallResult(false, true, 0, false, 0);
        }

        return new ElevatedHelperCallResult(
            valid.Succeeded != 0,
            false,
            valid.Win32Error,
            valid.IsMinimizedAfter != 0,
            unchecked((nint)(long)valid.ForegroundAfter));
    }

    internal void Stop()
    {
        string? pipeName;
        Process? process;
        lock (_stateGate)
        {
            _generation++;
            pipeName = _pipeName;
            process = _helperProcess;
            _pipeName = null;
            _helperPid = 0;
            _helperProcess = null;
        }

        if (!string.IsNullOrWhiteSpace(pipeName))
        {
            ScheduleBestEffortShutdown(pipeName);
        }

        process?.Dispose();
    }

    private static void ScheduleBestEffortShutdown(string pipeName)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var request = new HelperRequest
                {
                    Magic = ElevatedWindowControlRules.ProtocolMagic,
                    Version = ElevatedWindowControlRules.ProtocolVersion,
                    Command = CmdShutdown,
                    ExpectedPid = 0,
                    Hwnd = 0
                };
                await SendRequestAsync(pipeName, request, ShutdownTimeoutMs, CancellationToken.None);
            }
            catch
            {
                // Best-effort graceful stop; helper also exits automatically when BingLan exits.
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Stop();
        _startLock.Dispose();
    }

    private async Task<bool> TryPingAsync(CancellationToken cancellationToken)
    {
        string? pipeName;
        lock (_stateGate)
        {
            pipeName = _pipeName;
        }
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return false;
        }

        var request = new HelperRequest
        {
            Magic = ElevatedWindowControlRules.ProtocolMagic,
            Version = ElevatedWindowControlRules.ProtocolVersion,
            Command = CmdPing,
            ExpectedPid = 0,
            Hwnd = 0
        };
        var response = await SendRequestAsync(pipeName, request, 400, cancellationToken);
        return response is { Succeeded: not 0, IsElevatedHelper: not 0 };
    }

    private static async Task<HelperResponse?> SendRequestAsync(
        string pipeName,
        HelperRequest request,
        int connectTimeoutMs,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            await client.ConnectAsync(connectTimeoutMs, cancellationToken);

            var requestBytes = SerializeStruct(request);
            await client.WriteAsync(requestBytes, cancellationToken);
            await client.FlushAsync(cancellationToken);

            var responseBytes = new byte[Marshal.SizeOf<HelperResponse>()];
            var totalRead = 0;
            while (totalRead < responseBytes.Length)
            {
                var read = await client.ReadAsync(
                    responseBytes.AsMemory(totalRead, responseBytes.Length - totalRead),
                    cancellationToken);
                if (read == 0)
                {
                    return null;
                }
                totalRead += read;
            }

            var response = DeserializeStruct<HelperResponse>(responseBytes);
            if (response.Magic != ElevatedWindowControlRules.ProtocolMagic
                || response.Version != ElevatedWindowControlRules.ProtocolVersion)
            {
                return null;
            }
            return response;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool IsProcessAliveLocked()
    {
        if (_helperProcess is null || _helperPid <= 0)
        {
            return false;
        }
        try
        {
            return !_helperProcess.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private void ClearDeadProcess()
    {
        lock (_stateGate)
        {
            if (!IsProcessAliveLocked())
            {
                _helperProcess?.Dispose();
                _helperProcess = null;
                _helperPid = 0;
                _pipeName = null;
            }
        }
    }

    private static string? ResolveHelperPath()
    {
        var baseDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var candidate = Path.Combine(baseDir, ElevatedWindowControlRules.HelperExecutableName);
        if (!File.Exists(candidate))
        {
            return null;
        }

        try
        {
            if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(ElevatedWindowHelperMetadata.ExpectedSha256))
            {
                using var stream = File.OpenRead(candidate);
                var actualHash = Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(actualHash, ElevatedWindowHelperMetadata.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return candidate;
    }

    private static byte[] SerializeStruct<T>(T value) where T : unmanaged
    {
        var bytes = new byte[Marshal.SizeOf<T>()];
        MemoryMarshal.Write(bytes, in value);
        return bytes;
    }

    private static T DeserializeStruct<T>(ReadOnlySpan<byte> bytes) where T : unmanaged =>
        MemoryMarshal.Read<T>(bytes);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct HelperRequest
    {
        public uint Magic;
        public uint Version;
        public uint Command;
        public uint ExpectedPid;
        public ulong Hwnd;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct HelperResponse
    {
        public uint Magic;
        public uint Version;
        public uint Succeeded;
        public uint Win32Error;
        public uint IsMinimizedAfter;
        public uint IsElevatedHelper;
        public ulong ForegroundAfter;
    }
}

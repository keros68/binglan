using System.IO;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

/// <summary>
/// Reads the fixed local MyFinder Device Battery cache file
/// (<c>%LOCALAPPDATA%\MyFinderDeviceBattery\wireless-cache.json</c>) directly into a
/// <see cref="PeripheralBatterySnapshot"/> with reparse-point / handle-path verification,
/// a 128 KiB hard read cap, fast-path staleness re-evaluation, and one brief retry on
/// concurrent truncation or transient I/O errors.
/// </summary>
internal sealed class MyFinderBatteryCacheReader
{
    private const string FolderName = "MyFinderDeviceBattery";
    private const string CacheFileName = "wireless-cache.json";
    internal const int MaxCacheBytes = MyFinderCacheParser.MaxCacheBytes;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(300);

    private readonly TimeProvider _time;
    private readonly TimeSpan _staleWindow;
    private readonly object _cacheGate = new();
    private DateTime _lastWriteUtc;
    private long _lastLength = -1;
    private MyFinderParsedCache? _lastParsed;

    internal MyFinderBatteryCacheReader(TimeProvider? time = null, TimeSpan? staleWindow = null)
    {
        _time = time ?? TimeProvider.System;
        _staleWindow = staleWindow ?? MyFinderCacheParser.DefaultStaleWindow;
    }

    /// <summary>Returns the fixed cache file path for display in Settings, or null if unavailable.</summary>
    internal static string? GetCacheFilePath() =>
        ResolveFixedCachePaths() is { } paths ? paths.CacheFilePath : null;

    /// <summary>
    /// One-shot check intended solely for the Settings UI when opened; must never be polled
    /// in the background while BatteryHub is the active source.
    /// </summary>
    internal static bool HasCacheFile()
    {
        if (ResolveFixedCachePaths() is not { } paths)
        {
            return false;
        }

        try
        {
            // Verify the cache directory itself is not a reparse point before traversing into it.
            return Directory.Exists(paths.CacheDirectory)
                && LocalFileSecurity.TryCheckNoReparsePoint(paths.CacheDirectory)
                && File.Exists(paths.CacheFilePath)
                && LocalFileSecurity.TryCheckNoReparsePoint(paths.CacheFilePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal Task<PeripheralBatterySnapshot?> ReadSnapshotAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadWithRetryAsync(cancellationToken), cancellationToken);

    private async Task<PeripheralBatterySnapshot?> ReadWithRetryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ResolveFixedCachePaths() is not { } paths)
        {
            ClearFastPath();
            return Unavailable("无法定位本机应用数据目录。");
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return ReadOnce(paths.LocalAppData, paths.CacheDirectory, paths.CacheFilePath, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                ClearFastPath();
                return Unavailable("没有权限读取 MyFinder 电量缓存文件。");
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                if (attempt == 0)
                {
                    // Writer may be mid-replace or mid-write; wait briefly and retry once.
                    await Task.Delay(RetryDelay, _time, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                ClearFastPath();
                return Unavailable(exception is JsonException
                    ? "MyFinder 电量缓存文件格式无效。"
                    : "暂时无法读取 MyFinder 电量缓存文件。");
            }
        }

        ClearFastPath();
        return Unavailable("暂时无法读取 MyFinder 电量缓存。");
    }

    private PeripheralBatterySnapshot ReadOnce(
        string localAppData,
        string cacheDirectory,
        string cacheFilePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(cacheDirectory))
        {
            ClearFastPath();
            return Unavailable("未找到 MyFinder 电量缓存文件，请确认 MyFinder 正在运行");
        }

        if (!LocalFileSecurity.TryCheckNoReparsePoint(cacheDirectory))
        {
            ClearFastPath();
            return Unavailable("MyFinder 缓存路径未通过安全校验。");
        }

        if (!File.Exists(cacheFilePath))
        {
            ClearFastPath();
            return Unavailable("未找到 MyFinder 电量缓存文件，请确认 MyFinder 正在运行");
        }

        if (!LocalFileSecurity.TryCheckNoReparsePoint(cacheFilePath))
        {
            ClearFastPath();
            return Unavailable("MyFinder 缓存路径未通过安全校验。");
        }

        using var handle = File.OpenHandle(
            cacheFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            FileOptions.SequentialScan);

        var finalPath = LocalFileSecurity.TryGetFinalLocalPath(handle);
        if (finalPath is null || !LocalFileSecurity.IsPathUnderDirectory(finalPath, localAppData))
        {
            ClearFastPath();
            return Unavailable("MyFinder 缓存路径未通过安全校验。");
        }

        var fileLength = RandomAccess.GetLength(handle);
        if (fileLength <= 0)
        {
            throw new IOException("MyFinder cache file is currently empty.");
        }

        if (fileLength > MaxCacheBytes)
        {
            ClearFastPath();
            return Unavailable("MyFinder 缓存文件超过大小限制。");
        }

        var lastWriteUtc = DateTime.SpecifyKind(File.GetLastWriteTimeUtc(handle), DateTimeKind.Utc);
        var nowUtc = _time.GetUtcNow();

        lock (_cacheGate)
        {
            if (_lastParsed is not null && _lastWriteUtc == lastWriteUtc && _lastLength == fileLength)
            {
                return _lastParsed.ToSnapshot(nowUtc, _staleWindow);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var buffer = new byte[MaxCacheBytes + 1];
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = RandomAccess.Read(handle, buffer.AsSpan(totalRead), totalRead);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }

        if (totalRead == 0)
        {
            throw new IOException("MyFinder cache file was truncated during read.");
        }

        if (totalRead > MaxCacheBytes)
        {
            ClearFastPath();
            return Unavailable("MyFinder 缓存文件超过大小限制。");
        }

        var fileLastWriteOffset = new DateTimeOffset(lastWriteUtc, TimeSpan.Zero);
        var parsed = MyFinderCacheParser.ParseCache(buffer.AsSpan(0, totalRead), fileLastWriteOffset);

        // Cache fast-path metadata only if the handle metadata stayed consistent through the read.
        var stableLength = RandomAccess.GetLength(handle);
        var stableWriteUtc = DateTime.SpecifyKind(File.GetLastWriteTimeUtc(handle), DateTimeKind.Utc);
        if (stableLength == totalRead && stableWriteUtc == lastWriteUtc)
        {
            lock (_cacheGate)
            {
                _lastWriteUtc = lastWriteUtc;
                _lastLength = totalRead;
                _lastParsed = parsed;
            }
        }

        return parsed.ToSnapshot(_time.GetUtcNow(), _staleWindow);
    }

    private void ClearFastPath()
    {
        lock (_cacheGate)
        {
            _lastParsed = null;
            _lastLength = -1;
            _lastWriteUtc = default;
        }
    }

    private static PeripheralBatterySnapshot Unavailable(string message) =>
        new(
            PeripheralBatteryStatus.SourceUnavailable,
            Array.Empty<PeripheralDevice>(),
            null,
            ErrorMessage: message,
            IsCachedSource: true);

    private static (string LocalAppData, string CacheDirectory, string CacheFilePath)? ResolveFixedCachePaths()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return null;
        }

        try
        {
            var normalizedLocalAppData = Path.GetFullPath(localAppData);
            var cacheDirectory = Path.Combine(normalizedLocalAppData, FolderName);
            var cacheFilePath = Path.Combine(cacheDirectory, CacheFileName);
            return (normalizedLocalAppData, cacheDirectory, cacheFilePath);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}

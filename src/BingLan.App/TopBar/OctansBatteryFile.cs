using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.TopBar;

internal static class OctansBatteryFile
{
    // Octans v3 emits at most 16 KiB per report. Keep room for a partial write
    // plus the previous report, including UTF-16 LE output from Windows PowerShell.
    private const int TailBytes = 64 * 1024;

    internal static PeripheralBatterySnapshot Read(string path, PeripheralBatterySnapshot windows)
    {
        try
        {
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
                || path.AsSpan(2).Contains(':') || path.Contains('/') || path.Contains('\0')
                || !(path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                     || path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                || path.Contains(@"..\", StringComparison.Ordinal)
                || !LocalFileSecurity.IsLocalDrive(path))
                return OctansBattery.Unavailable(windows);

            // Check ancestors before resolving short names or opening the file.
            for (var i = 3; i < path.Length; i++)
            {
                if (path[i] == '\\' && !LocalFileSecurity.TryCheckNoReparsePoint(path[..i]))
                    return OctansBattery.Unavailable(windows);
            }
            if (!LocalFileSecurity.TryCheckNoReparsePoint(path))
                return OctansBattery.Unavailable(windows);

            path = Path.GetFullPath(path);
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!string.Equals(path, LocalFileSecurity.TryGetFinalLocalPath(file), StringComparison.OrdinalIgnoreCase))
                return OctansBattery.Unavailable(windows);

            var length = RandomAccess.GetLength(file);
            if (length == 0) return OctansBattery.Unavailable(windows);
            var count = (int)Math.Min(length, TailBytes);
            var buffer = ArrayPool<byte>.Shared.Rent(count);
            try
            {
                var bytes = buffer.AsSpan(0, count);
                var offset = length - count;
                if (RandomAccess.Read(file, bytes, offset) != count)
                    return OctansBattery.Unavailable(windows);
                var uptime = (long)NativeMethods.GetTickCount64();
                // An old file from a different boot can contain a plausible relative timestamp.
                // Fail closed on ambiguous timestamps (including a large clock correction).
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddMilliseconds(-uptime))
                    return OctansBattery.Unavailable(windows, "文件时间早于本次开机，请重新生成 Octans 文件。");

                // A UTF-16 key contains raw NULs, which valid UTF-8 JSON cannot contain.
                // The reverse is not true: UTF-16 device names can mimic UTF-8 keys.
                var utf16Key = bytes.LastIndexOf(MemoryMarshal.AsBytes("\"api_version\"".AsSpan()));
                if (utf16Key >= 0)
                {
                    if ((utf16Key & 1) != 0) bytes = bytes[1..];
                    var chars = MemoryMarshal.Cast<byte, char>(bytes).TrimEnd();
                    var last = chars.LastIndexOf('\n');
                    if (last > 0) chars = chars[(chars[..last].TrimEnd().LastIndexOf('\n') + 1)..];
                    return OctansBattery.Merge(windows, Encoding.UTF8.GetBytes(chars.ToString()), uptime);
                }
                return OctansBattery.Merge(windows, bytes, uptime);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return OctansBattery.Unavailable(windows);
        }
    }
}

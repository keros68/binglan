using System.IO;
using System.Text;
using BingLan.App.Interop;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.TopBar;

/// <summary>
/// Shared local-file handle and path validation helpers for TopBar peripheral battery readers.
/// </summary>
internal static class LocalFileSecurity
{
    private const string WindowsExtendedPathPrefix = @"\\?\";
    private const uint MaxFinalPathChars = 32768;

    internal static bool IsLocalDrive(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            return new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool TryCheckNoReparsePoint(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Resolves the normalized final path of an already-opened file handle and ensures it lives
    /// on a local fixed/removable/RAM drive (rejecting UNC shares and device paths).
    /// </summary>
    internal static string? TryGetFinalLocalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(260);
        var length = NativeMethods.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity && length <= MaxFinalPathChars)
        {
            buffer.EnsureCapacity((int)length + 1);
            length = NativeMethods.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }

        if (length <= WindowsExtendedPathPrefix.Length || length >= buffer.Capacity)
        {
            return null;
        }

        var raw = buffer.ToString(0, (int)length);
        if (!raw.StartsWith(WindowsExtendedPathPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var stripped = raw[WindowsExtendedPathPrefix.Length..];
        if (stripped.Length <= 3 || !char.IsAsciiLetter(stripped[0]) || stripped[1] != ':'
            || stripped[2] != Path.DirectorySeparatorChar)
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(stripped);
            return IsLocalDrive(fullPath) ? fullPath : null;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns true only when <paramref name="candidatePath"/> is strictly located inside
    /// <paramref name="rootDirectory"/> (guarded against prefix-confusion paths).
    /// </summary>
    internal static bool IsPathUnderDirectory(string candidatePath, string rootDirectory)
    {
        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath);
            var fullRoot = Path.GetFullPath(rootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullRoot.Length == 0)
            {
                return false;
            }

            var prefix = fullRoot + Path.DirectorySeparatorChar;
            return fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}

using System.Runtime.InteropServices;
using BingLan.App.Interop;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Services;

internal readonly record struct DirectoryIdentity(uint Volume, uint IndexHigh, uint IndexLow)
{
    internal static DirectoryIdentity? Read(string directory)
    {
        using var handle = NativeMethods.OpenDirectory(directory);
        return Read(handle);
    }

    internal static DirectoryIdentity? Read(SafeFileHandle handle)
    {
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var information)
            && (information.Attributes & 0x10) != 0
            && (information.FileIndexHigh != 0 || information.FileIndexLow != 0)
            ? new(information.VolumeSerialNumber, information.FileIndexHigh, information.FileIndexLow)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Services;

internal readonly record struct DirectoryIdentity(uint Volume, uint IndexHigh, uint IndexLow)
{
    private const uint OpenExisting = 3;
    private const uint ShareReadWriteDelete = 7;
    private const uint BackupSemantics = 0x02000000;

    // Metadata queries run on the file-watcher worker, never the dispatcher.
    internal static DirectoryIdentity? Read(string directory)
    {
        using var handle = CreateFileW(directory, 0, ShareReadWriteDelete, 0,
            OpenExisting, BackupSemantics, 0);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}

using System.IO;
using BingLan.App.Interop;
using BingLan.App.TopBar;
using BingLan.Core.Services;
using Microsoft.Win32.SafeHandles;

namespace BingLan.App.Services;

internal enum FolderMoveResult { Moved, Conflict, Unavailable, Incomplete }

internal readonly record struct FolderMoveOutcome(
    FolderMoveResult Status, IReadOnlyList<(string Original, string Actual)>? Renamed = null);

internal static class ShellFileOperation
{
    internal delegate int Execute(ref NativeMethods.ShFileOperation operation);

    // Shell 文件操作可能显示系统对话框，使用独立 STA。
    internal static Task<T> RunAsync<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static Task<FolderMoveOutcome> MoveAsync(
        string desktop, string[] files, string folder, DirectoryIdentity expectedFolder, nint owner,
        Execute? execute = null) =>
        RunAsync<FolderMoveOutcome>(() =>
        {
            // 确认期间允许用户改名；确认后只接受悬停时的目录，并保持到系统移动结束。
            using var target = NativeMethods.OpenDirectory(folder, preventRename: true);
            if (DirectoryIdentity.Read(target) != expectedFolder || !RecycleBin.IsOnFixedLocalDrive(desktop)
                || !UnclaimedDesktopRules.CanMoveIntoFolder(desktop, files, folder))
            {
                return new(FolderMoveResult.Unavailable);
            }
            if (files.Any(path => Path.Exists(Path.Combine(folder, Path.GetFileName(path)))))
            {
                return new(FolderMoveResult.Conflict);
            }

            // 同一桌面目录内按句柄跟踪原文件，不按“副本”后缀或目录差集猜测系统另取的名称。
            var handles = new List<SafeFileHandle>(files.Length);
            try
            {
                foreach (var file in files)
                {
                    var handle = NativeMethods.TrackFilePath(file);
                    handles.Add(handle);
                    if (handle.IsInvalid)
                    {
                        return new(FolderMoveResult.Unavailable);
                    }
                }
                var operation = new NativeMethods.ShFileOperation
                {
                    Window = owner,
                    Function = NativeMethods.FoMove,
                    From = string.Join('\0', files) + "\0\0",
                    To = folder + "\0\0",
                    Flags = NativeMethods.FofAllowUndo | NativeMethods.FofRenameOnCollision
                        | NativeMethods.FofNoConnectedElements | NativeMethods.FofSilent | NativeMethods.FofNoErrorUi
                };
                var code = (execute ?? NativeMethods.SHFileOperation)(ref operation);
                var complete = code == 0 && !operation.AnyOperationsAborted;
                var renamed = new List<(string, string)>();
                for (var i = 0; i < files.Length; i++)
                {
                    var actual = LocalFileSecurity.TryGetFinalLocalPath(handles[i]);
                    if (actual is null || !string.Equals(Path.GetDirectoryName(actual), folder, StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(actual))
                    {
                        complete = false;
                        continue;
                    }
                    var name = Path.GetFileName(files[i]);
                    if (!string.Equals(name, Path.GetFileName(actual), StringComparison.Ordinal))
                    {
                        renamed.Add((name, Path.GetFileName(actual)));
                    }
                }
                return new(complete ? FolderMoveResult.Moved : FolderMoveResult.Incomplete, renamed);
            }
            finally
            {
                foreach (var handle in handles)
                {
                    handle.Dispose();
                }
            }
        });
}

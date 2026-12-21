using System.IO;
using BingLan.App.Interop;
using BingLan.Core.Services;

namespace BingLan.App.Services;

internal enum FolderMoveResult { Moved, Conflict, Unavailable, Incomplete }

internal static class ShellFileOperation
{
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

    internal static Task<FolderMoveResult> MoveAsync(string desktop, string[] files, string folder, nint owner) =>
        RunAsync(() =>
        {
            if (!RecycleBin.IsOnFixedLocalDrive(desktop)
                || !UnclaimedDesktopRules.CanMoveIntoFolder(desktop, files, folder))
            {
                return FolderMoveResult.Unavailable;
            }
            if (files.Any(path => Path.Exists(Path.Combine(folder, Path.GetFileName(path)))))
            {
                return FolderMoveResult.Conflict;
            }

            // 整批交给资源管理器记录一次撤销。检查后若又出现同名项，让系统另取文件名。
            var operation = new NativeMethods.ShFileOperation
            {
                Window = owner,
                Function = NativeMethods.FoMove,
                From = string.Join('\0', files) + "\0\0",
                To = folder + "\0\0",
                Flags = NativeMethods.FofAllowUndo | NativeMethods.FofRenameOnCollision
                    | NativeMethods.FofNoConnectedElements | NativeMethods.FofSilent | NativeMethods.FofNoErrorUi
            };
            var code = NativeMethods.SHFileOperation(ref operation);
            return code == 0 && !operation.AnyOperationsAborted && files.All(path => !Path.Exists(path))
                ? FolderMoveResult.Moved : FolderMoveResult.Incomplete;
        });
}

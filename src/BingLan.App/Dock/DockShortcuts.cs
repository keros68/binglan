using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Dock;

/// <summary>
/// Turns programs and shortcuts into dock pins, and reads the apps the user pinned to the
/// Windows taskbar. Only shortcuts to programs become pins; shortcuts to documents,
/// folders or Store apps without a program path are skipped.
/// </summary>
internal static class DockShortcuts
{
    private const int StgmRead = 0;
    private const uint SlgpRawPath = 0x4;
    private const int PathBufferChars = 1024;
    private const int ArgumentsBufferChars = 2048;
    private const string ShellIdListFormat = "Shell IDList Array";
    /// <summary>此电脑、回收站等系统位置从文件收纳盒拖出时携带的位置列表（shell: 形式）。</summary>
    internal const string SystemPlaceDragFormat = "BingLan.SystemPlaces";
    private const uint DesktopAbsoluteParsingName = 0x80028000;

    private static string TaskbarPinFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    /// <summary>The apps pinned to the Windows taskbar, in their file name order.</summary>
    internal static IReadOnlyList<DockPinnedApp> ReadTaskbarPins()
    {
        if (!Directory.Exists(TaskbarPinFolder))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(TaskbarPinFolder, "*.lnk")
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .Select(CreatePin)
                .OfType<DockPinnedApp>()
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Start menu entries that are not apps people pin.
    private static readonly string[] SkippedNames = ["卸载", "uninstall", "帮助", "help", "readme", "说明", "官网", "website", "修复", "repair"];

    internal static bool IsSkippedShortcutName(string name) =>
        SkippedNames.Any(skipped => name.Contains(skipped, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Start menu programs and packaged applications registered with Windows, sorted by name.
    /// </summary>
    internal static IReadOnlyList<DockPinnedApp> ReadStartMenuApps() =>
        ReadStartMenuApps(preserveLaunchVariants: false);

    internal static IReadOnlyList<DockPinnedApp> ReadStartMenuApps(bool preserveLaunchVariants,
        IDictionary<DockPinnedApp, string>? startMenuFolders = null,
        IEnumerable<string>? startMenuRoots = null,
        IDictionary<DockPinnedApp, string>? shortcutPaths = null,
        IDictionary<DockPinnedApp, (string Path, int Index)>? shortcutIcons = null,
        bool includePackages = true)
    {
        var packages = includePackages && startMenuRoots is null ? PackagedAppCatalog.ReadAsync() : null;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        var apps = new Dictionary<string, DockPinnedApp>(preserveLaunchVariants
            ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        // Keep scratch space local to this scan. Other scans can run concurrently.
        var pathBuffer = new StringBuilder(PathBufferChars);
        var argsBuffer = new StringBuilder(ArgumentsBufferChars);
        foreach (var folder in startMenuRoots ?? new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
                 })
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }
            foreach (var shortcut in Directory.EnumerateFiles(folder, "*.lnk", options))
            {
                var name = Path.GetFileNameWithoutExtension(shortcut);
                if (IsSkippedShortcutName(name))
                {
                    continue;
                }
                var resolved = ResolveShortcut(shortcut, shortcutIcons is not null, pathBuffer, argsBuffer);
                if (CreateProgramPin(shortcut, resolved) is { ExecutablePath: { } path } app)
                {
                    if (apps.TryAdd(Key(path, app), app))
                    {
                        if (startMenuFolders is not null
                            && Path.GetFileName(Path.GetDirectoryName(shortcut)) is { Length: > 0 } group)
                        {
                            startMenuFolders.Add(app, group);
                        }
                        shortcutPaths?.Add(app, shortcut);
                        if (resolved?.IconLocation is { } icon)
                        {
                            shortcutIcons?.Add(app, icon);
                        }
                    }
                }
            }
        }
        // The Start menu's File Explorer entry points at a shell object rather than a
        // program, so it is added by its program here. Other shortcuts that start
        // explorer.exe (with a folder argument) would pin the same program, so this entry
        // replaces them.
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (CreatePin(explorer) is { ExecutablePath: { } explorerPath } fileExplorer)
        {
            fileExplorer.DisplayName = "文件资源管理器";
            var key = Key(explorerPath, fileExplorer);
            if (apps.TryGetValue(key, out var replaced))
            {
                shortcutIcons?.Remove(replaced);
            }
            apps[key] = fileExplorer;
        }
        // The Start menu's Control Panel entry also points at a shell object with an empty
        // TargetPath, so add control.exe directly and deduplicate bare control.exe entries.
        if (ResolveControlPanelExecutablePath() is { } control
            && CreatePin(control) is { ExecutablePath: { } controlPath } controlPanel)
        {
            controlPanel.DisplayName = AppDisplayNameRules.TryResolveCanonicalName(controlPath) ?? "控制面板";
            foreach (var duplicate in apps
                         .Where(entry => IsDuplicateControlPanelEntry(entry.Value, preserveLaunchVariants))
                         .ToArray())
            {
                apps.Remove(duplicate.Key);
                startMenuFolders?.Remove(duplicate.Value);
                shortcutPaths?.Remove(duplicate.Value);
                shortcutIcons?.Remove(duplicate.Value);
            }
            apps[Key(controlPath, controlPanel)] = controlPanel;
        }
        // The packaged Calculator need not have a Start menu .lnk. Use the Windows
        // launcher, keeping an existing shortcut and its icon when already indexed.
        var calculator = Path.Combine(Environment.SystemDirectory, "calc.exe");
        var calculatorPin = CreatePin(calculator);
        if (calculatorPin is not null)
        {
            calculatorPin.DisplayName = AppDisplayNameRules.TryResolveCanonicalName(calculator) ?? "计算器";
            apps.TryAdd(Key(calculator, calculatorPin), calculatorPin);
        }
        IEnumerable<DockPinnedApp> choices = apps.Values;
        if (packages is not null)
            choices = choices.Concat(PackagedAppRules.AdditionalApps(
                PackagedAppCatalog.GetAvailable(packages), calculatorPin is not null));
        return choices.OrderBy(app => app.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();

        string Key(string path, DockPinnedApp app) => preserveLaunchVariants
            ? LaunchVariantKey(path, app.Arguments, app.WorkingDirectory) : path;
    }

    internal static string? ResolveControlPanelExecutablePath(
        string? systemDirectory = null,
        string? windowsDirectory = null,
        Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        string?[] candidateDirectories =
        [
            string.IsNullOrWhiteSpace(systemDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.System)
                : systemDirectory,
            string.IsNullOrWhiteSpace(windowsDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
                : windowsDirectory
        ];

        foreach (var directory in candidateDirectories)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, "control.exe");
            if (exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsDuplicateControlPanelEntry(DockPinnedApp app, bool preserveLaunchVariants)
    {
        if (string.IsNullOrWhiteSpace(app.ExecutablePath)
            || !string.Equals(Path.GetFileName(app.ExecutablePath), "control.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !preserveLaunchVariants || string.IsNullOrWhiteSpace(app.Arguments);
    }

    internal static string LaunchVariantKey(string path, string? arguments, string? workingDirectory)
    {
        var target = NormalizePath(path);
        var directory = workingDirectory is { Length: > 0 }
            ? NormalizePath(workingDirectory).TrimEnd('\\', '/') : null;
        if (Path.IsPathFullyQualified(target)
            && string.Equals(directory, Path.GetDirectoryName(target)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            directory = null;
        // Windows paths ignore case; arguments belong to the program and retain it.
        return string.Join('\0', target.TrimEnd('\\', '/').ToUpperInvariant(), arguments, directory?.ToUpperInvariant());

        static string NormalizePath(string path)
        {
            if (!Path.IsPathFullyQualified(path)) return path;
            try { return Path.GetFullPath(path); }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException) { return path; }
        }
    }

    /// <summary>
    /// Classifies a dropped file-system path using its real target and directory state.
    /// File-system and shortcut reads run through the background entry points below.
    /// </summary>
    private static DroppedPathInfo InspectDroppedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new DroppedPathInfo(string.Empty, string.Empty, IsDirectory: false, IsProgram: false);
        }

        var trimmed = path.Trim();
        if (DockFileDropRules.IsExecutablePath(trimmed))
        {
            return new DroppedPathInfo(path, trimmed, IsDirectory: false, IsProgram: true);
        }

        if (string.Equals(Path.GetExtension(trimmed), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = ResolveShortcut(trimmed);
            if (resolved is null || DockFileDropRules.IsExecutablePath(resolved.TargetPath))
            {
                return new DroppedPathInfo(
                    path,
                    resolved?.TargetPath ?? trimmed,
                    IsDirectory: false,
                    IsProgram: true);
            }

            var targetIsDirectory = Directory.Exists(resolved.TargetPath);
            return new DroppedPathInfo(path, resolved.TargetPath, targetIsDirectory, IsProgram: false);
        }

        return new DroppedPathInfo(path, trimmed, Directory.Exists(trimmed), IsProgram: false);
    }

    internal static Task<IReadOnlyList<DroppedPathInfo>> InspectDroppedPathsAsync(IEnumerable<string> paths) =>
        Task.Run<IReadOnlyList<DroppedPathInfo>>(() => paths
            .Select(InspectDroppedPath)
            .ToArray());

    /// <summary>Reads dropped files, folders and shortcuts off the caller's thread.</summary>
    internal static Task<IReadOnlyList<DockPinnedApp>> CreatePinsAsync(IEnumerable<string> paths) =>
        Task.Run<IReadOnlyList<DockPinnedApp>>(() => paths
            .Select(path => CreatePin(path) ?? CreatePathPin(path))
            .OfType<DockPinnedApp>()
            .ToArray());

    internal static bool HasShellItemDrop(System.Windows.IDataObject data) =>
        data is IDataObject
        && (data.GetDataPresent(SystemPlaceDragFormat) || data.GetDataPresent(ShellIdListFormat, autoConvert: false));

    internal static IReadOnlyList<DockPinnedApp> ReadSystemPlacePins(IDataObject data)
    {
        var pins = new List<DockPinnedApp>();
        if (data is System.Windows.IDataObject wpfData
            && wpfData.GetData(SystemPlaceDragFormat) is string[] places)
        {
            pins.AddRange(places.Select(DockPinRules.CreateFromSystemPlace).OfType<DockPinnedApp>());
            return pins;
        }
        if (DockNativeMethods.SHCreateShellItemArrayFromDataObject(data, typeof(DockNativeMethods.IShellItemArray).GUID, out var items) != 0)
        {
            return pins;
        }
        try
        {
            if (items.GetCount(out var count) != 0)
            {
                return pins;
            }
            for (uint index = 0; index < count; index++)
            {
                if (items.GetItemAt(index, out var item) != 0)
                {
                    continue;
                }
                nint name = 0;
                try
                {
                    if (item.GetDisplayName(DesktopAbsoluteParsingName, out name) == 0
                        && DockPinRules.CreateFromSystemPlace(Marshal.PtrToStringUni(name)) is { } pin)
                    {
                        pins.Add(pin);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(name);
                    Marshal.ReleaseComObject(item);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(items);
        }
        return pins;
    }

    /// <summary>A pin for a program or a shortcut to one, or null for anything else.</summary>
    internal static DockPinnedApp? CreatePin(string path) => CreateProgramPin(path,
        Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? ResolveShortcut(path) : null);

    private static DockPinnedApp? CreateProgramPin(string path, ResolvedShortcut? resolved)
    {
        var target = resolved?.TargetPath ?? path;
        if (!Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(target))
        {
            return null;
        }

        var app = DockPinRules.CreateFromExecutable(target);
        if (app is null)
        {
            return null;
        }

        // A shortcut names how the program is meant to be started; without its
        // arguments and working directory some programs (AutoCAD, game launchers)
        // refuse to start. Like Explorer, an empty working directory means the
        // program's own folder.
        app.Arguments = resolved?.Arguments;
        app.WorkingDirectory = string.IsNullOrWhiteSpace(resolved?.WorkingDirectory)
            ? Path.GetDirectoryName(target)
            : resolved.WorkingDirectory;

        // A shortcut's own name ("微信") reads better than the program's ("Weixin"),
        // while known raw English/pinyin shortcut names normalize to readable Chinese names.
        if (resolved is not null)
        {
            var shortcutName = Path.GetFileNameWithoutExtension(path);
            app.DisplayName = AppDisplayNameRules.Normalize(shortcutName, target) ?? shortcutName;
        }
        else
        {
            app.DisplayName = DockAppResolver.GetFileDescription(target) ?? app.DisplayName;
        }
        return app;
    }

    /// <summary>
    /// A pin for an existing folder or file, or for the folder or file a shortcut points
    /// at; null when nothing exists there. Only the path is recorded.
    /// </summary>
    internal static DockPinnedApp? CreatePathPin(string path)
    {
        var isShortcut = Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase);
        var target = isShortcut ? ResolveShortcut(path)?.TargetPath : path;
        if (string.IsNullOrWhiteSpace(target) || !(Directory.Exists(target) || File.Exists(target)))
        {
            return null;
        }

        // A file keeps its full name ("报告.docx") since the extension tells what it is.
        return DockPinRules.CreateFromPath(
            target,
            isShortcut ? Path.GetFileNameWithoutExtension(path) : null);
    }

    internal static string? TryResolveShortcutTarget(string shortcut) =>
        ResolveShortcut(shortcut)?.TargetPath;

    private sealed record ResolvedShortcut(string TargetPath, string Arguments, string WorkingDirectory,
        (string Path, int Index)? IconLocation);

    private static ResolvedShortcut? ResolveShortcut(string shortcut, bool readIcon = false,
        StringBuilder? pathBuffer = null, StringBuilder? argsBuffer = null)
    {
        object? comObject = null;
        try
        {
            comObject = new ShellLink();
            var persistFile = (IPersistFile)comObject;
            // STGM_READ only; never call IShellLinkW.Resolve so offline network targets
            // cannot stall or show shell dialogs.
            persistFile.Load(shortcut, StgmRead);

            var link = (IShellLinkW)comObject;
            var pathBuilder = pathBuffer?.Clear() ?? new StringBuilder(PathBufferChars);
            link.GetPath(pathBuilder, pathBuilder.Capacity, 0, 0);
            if (pathBuilder.Length == 0)
            {
                link.GetPath(pathBuilder, pathBuilder.Capacity, 0, SlgpRawPath);
            }

            var targetPath = pathBuilder.ToString();
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return null;
            }

            var argsBuilder = argsBuffer?.Clear() ?? new StringBuilder(ArgumentsBufferChars);
            link.GetArguments(argsBuilder, argsBuilder.Capacity);

            pathBuilder.Clear();
            link.GetWorkingDirectory(pathBuilder, pathBuilder.Capacity);
            var workingDirectory = pathBuilder.ToString();

            return new ResolvedShortcut(
                ExpandShortPath(Environment.ExpandEnvironmentVariables(targetPath)),
                // Arguments stay verbatim: they belong to the target program and may
                // contain text that looks like a variable (cmd's %CD%, format strings).
                argsBuilder.ToString().Trim(),
                ExpandShortPath(Environment.ExpandEnvironmentVariables(workingDirectory).Trim()),
                readIcon ? ReadShortcutIconLocation(link, pathBuilder.Clear()) : null);
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (comObject is not null && Marshal.IsComObject(comObject))
            {
                Marshal.FinalReleaseComObject(comObject);
            }
        }
    }

    private static string ExpandShortPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.Contains('~'))
        {
            return path;
        }

        var buffer = new StringBuilder(PathBufferChars);
        var length = DockNativeMethods.GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
        if (length == 0)
        {
            return path;
        }

        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = DockNativeMethods.GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
            if (length == 0 || length >= buffer.Capacity)
            {
                return path;
            }
        }

        return buffer.ToString();
    }

    private static (string Path, int Index)? ReadShortcutIconLocation(IShellLinkW link, StringBuilder path)
    {
        try
        {
            link.GetIconLocation(path, path.Capacity, out var index);
            var expanded = Environment.ExpandEnvironmentVariables(path.ToString()).Trim().Trim('"');
            return expanded.Length > 0 ? (expanded, index) : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    internal sealed class ShellLink;

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}

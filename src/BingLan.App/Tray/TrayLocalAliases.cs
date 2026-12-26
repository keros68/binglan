using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using BingLan.App.Dock;
using BingLan.Core.Dock;
using Microsoft.Win32;

namespace BingLan.App.Tray;

/// <summary>
/// Read-only local metadata and display-name lookup for tray executables:
/// multi-language PE version resources, Windows MuiCache, Uninstall registry,
/// Start Menu shortcuts, and packaged AppModel (MSIX/Store) registrations.
/// </summary>
internal static class TrayLocalAliases
{
    private const int MaximumMetadataCacheEntries = 256;
    private const int MaximumPeVersionBytes = 2 * 1024 * 1024;
    private const int MaximumPeTranslations = 32;
    private const int MaximumIndirectStringCacheEntries = 256;
    private const long MuiCacheTtlMs = 60_000;
    private const long SlowIndexTtlMs = 300_000;

    internal sealed record PeMetadata(string Product, string Description, string[] LocalizedNames)
    {
        internal static readonly PeMetadata Empty = new("", "", []);
    }

    internal sealed record PathAliasIndex(
        Dictionary<string, string> ByExecutablePath,
        Dictionary<string, string?> ByInstallDirectory)
    {
        internal static readonly PathAliasIndex Empty = new(
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase));
    }

    internal sealed record AliasSnapshot(
        Dictionary<string, string> MuiFriendlyNames,
        PathAliasIndex Uninstall,
        PathAliasIndex StartMenu,
        Dictionary<string, string> AppModelByRoot);

    private static readonly ConcurrentDictionary<string, PeMetadata> PeMetadataCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> IndirectStringCache = new(StringComparer.Ordinal);
    private static readonly object CacheGate = new();
    private static long _muiCacheTick;
    private static Dictionary<string, string> _muiFriendlyNames = new(StringComparer.OrdinalIgnoreCase);
    private static long _uninstallCacheTick;
    private static PathAliasIndex _uninstallIndex = PathAliasIndex.Empty;
    private static long _startMenuCacheTick;
    private static int _startMenuRefreshing;
    private static PathAliasIndex _startMenuIndex = PathAliasIndex.Empty;
    private static long _appModelCacheTick;
    private static Dictionary<string, string> _appModelByRoot = new(StringComparer.OrdinalIgnoreCase);

    internal static AliasSnapshot CaptureSnapshot() => new(
        ReadMuiFriendlyNames(),
        ReadUninstallAliases(),
        ReadStartMenuAliases(),
        ReadAppModelAliases());

    internal static void TrimIdleCaches()
    {
        PeMetadataCache.Clear();
        IndirectStringCache.Clear();
        lock (CacheGate)
        {
            _muiFriendlyNames = new(StringComparer.OrdinalIgnoreCase);
            _muiCacheTick = 0;
            _uninstallIndex = PathAliasIndex.Empty;
            _uninstallCacheTick = 0;
            if (Volatile.Read(ref _startMenuRefreshing) == 0)
            {
                _startMenuIndex = PathAliasIndex.Empty;
                _startMenuCacheTick = 0;
            }
            _appModelByRoot = new(StringComparer.OrdinalIgnoreCase);
            _appModelCacheTick = 0;
        }
    }

    internal static bool IsLocalFilePath(string path)
    {
        if (path.Length < 3 || !Path.IsPathFullyQualified(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        try
        {
            return new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return false;
        }
    }

    internal static PeMetadata ReadPeMetadata(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !IsLocalFilePath(path)) return PeMetadata.Empty;
        if (PeMetadataCache.TryGetValue(path, out var cached)) return cached;
        var metadata = ReadPeMetadataUncached(path);
        if (PeMetadataCache.Count >= MaximumMetadataCacheEntries) PeMetadataCache.Clear();
        PeMetadataCache[path] = metadata;
        return metadata;
    }

    internal static string[] CollectAliases(
        AliasSnapshot snapshot,
        string path,
        PeMetadata metadata,
        IEnumerable<string>? ownerWindowTitles = null)
    {
        var list = new List<string>(8);
        void Add(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            var trimmed = candidate.Trim();
            if (trimmed.Length >= 2 && !list.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                list.Add(trimmed);
        }

        foreach (var localized in metadata.LocalizedNames) Add(localized);

        if (path.Length > 0)
        {
            Add(AppDisplayNameRules.TryResolveCanonicalName(path, metadata.Product));
            Add(AppDisplayNameRules.TryResolveCanonicalName(path, metadata.Description));
            if (snapshot.MuiFriendlyNames.TryGetValue(path, out var muiName)) Add(muiName);
            Add(LookupPathAlias(snapshot.Uninstall, path));
            Add(LookupPathAlias(snapshot.StartMenu, path));
            Add(LookupAppModelDisplayName(snapshot.AppModelByRoot, path));
        }

        if (ownerWindowTitles is not null)
        {
            foreach (var title in ownerWindowTitles) Add(title);
        }

        return list.Count == 0 ? [] : list.ToArray();
    }

    private static PeMetadata ReadPeMetadataUncached(string path)
    {
        var primaryProduct = "";
        var primaryDescription = "";
        var localized = new List<string>(4);
        void AddLocalized(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var trimmed = value.Trim();
            if (trimmed.Length >= 2 && !localized.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                localized.Add(trimmed);
        }

        try
        {
            var size = GetFileVersionInfoSizeW(path, out _);
            if (size is > 0 and <= MaximumPeVersionBytes)
            {
                var buffer = new byte[size];
                if (GetFileVersionInfoW(path, 0, size, buffer))
                {
                    var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                    try
                    {
                        var basePtr = handle.AddrOfPinnedObject();
                        var translations = new List<(ushort Lang, ushort CodePage)>(4);
                        if (VerQueryValueW(basePtr, @"\VarFileInfo\Translation", out var transPtr, out var transBytes)
                            && transPtr != 0 && transBytes >= 4)
                        {
                            var count = Math.Min((int)(transBytes / 4), MaximumPeTranslations);
                            for (var i = 0; i < count; i++)
                            {
                                var lang = unchecked((ushort)Marshal.ReadInt16(transPtr, i * 4));
                                var cp = unchecked((ushort)Marshal.ReadInt16(transPtr, i * 4 + 2));
                                translations.Add((lang, cp));
                            }
                        }

                        // Prioritize Simplified/Traditional Chinese & current UI culture tables first if present,
                        // while still preserving all available translation tables.
                        foreach (var (lang, cp) in translations)
                        {
                            var prefix = $@"\StringFileInfo\{lang:X4}{cp:X4}\";
                            var prod = QueryVersionString(basePtr, prefix + "ProductName");
                            var desc = QueryVersionString(basePtr, prefix + "FileDescription");
                            if (primaryProduct.Length == 0 && prod.Length > 0) primaryProduct = prod;
                            if (primaryDescription.Length == 0 && desc.Length > 0) primaryDescription = desc;
                            AddLocalized(prod);
                            AddLocalized(desc);
                        }
                    }
                    finally
                    {
                        handle.Free();
                    }
                }
            }
        }
        catch (Exception exception) when (IsReadFailure(exception) || exception is System.ComponentModel.Win32Exception) { }

        if (primaryProduct.Length == 0 && primaryDescription.Length == 0)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                primaryProduct = info.ProductName?.Trim() ?? "";
                primaryDescription = info.FileDescription?.Trim() ?? "";
                AddLocalized(primaryProduct);
                AddLocalized(primaryDescription);
            }
            catch (Exception exception) when (IsReadFailure(exception) || exception is System.ComponentModel.Win32Exception) { }
        }

        // Remove primary values from LocalizedNames to avoid redundant checks when Product/Description are checked directly.
        localized.RemoveAll(name =>
            name.Equals(primaryProduct, StringComparison.OrdinalIgnoreCase)
            || name.Equals(primaryDescription, StringComparison.OrdinalIgnoreCase));

        return new PeMetadata(primaryProduct, primaryDescription, localized.Count == 0 ? [] : localized.ToArray());
    }

    private static string QueryVersionString(nint versionBlock, string subBlock)
    {
        if (!VerQueryValueW(versionBlock, subBlock, out var valuePtr, out var charCount)
            || valuePtr == 0 || charCount == 0)
        {
            return "";
        }
        var text = Marshal.PtrToStringUni(valuePtr, (int)Math.Min(charCount, 512));
        return text is null ? "" : text.TrimEnd('\0').Trim();
    }

    // The classic panel needs names even on systems without NotifyIconSettings.
    // Reuse Windows' name cache and already-read PE metadata without opening every running executable.
    internal static IEnumerable<string> ClassicNames(string path)
    {
        if (ReadMuiFriendlyNames().TryGetValue(path, out var friendly)) yield return friendly;
        if (!PeMetadataCache.TryGetValue(path, out var metadata)) yield break;
        yield return metadata.Product;
        yield return metadata.Description;
        foreach (var name in metadata.LocalizedNames) yield return name;
    }

    private static Dictionary<string, string> ReadMuiFriendlyNames()
    {
        var now = Environment.TickCount64;
        lock (CacheGate)
        {
            if (_muiCacheTick != 0 && now - _muiCacheTick < MuiCacheTtlMs) return _muiFriendlyNames;
        }
        var fresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", writable: false);
            if (key is not null)
            {
                const string suffix = ".FriendlyAppName";
                foreach (var valueName in key.GetValueNames().Take(4096))
                {
                    if (!valueName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    var rawPath = valueName[..^suffix.Length];
                    if (rawPath.Length < 3 || !Path.IsPathFullyQualified(rawPath)) continue;
                    if (key.GetValue(valueName) is not string friendly || string.IsNullOrWhiteSpace(friendly)) continue;
                    try
                    {
                        fresh[Path.GetFullPath(rawPath)] = friendly.Trim();
                    }
                    catch (Exception exception) when (IsReadFailure(exception)) { }
                }
            }
        }
        catch (Exception exception) when (IsReadFailure(exception)) { }
        lock (CacheGate)
        {
            _muiFriendlyNames = fresh;
            _muiCacheTick = now;
        }
        return fresh;
    }

    private static PathAliasIndex ReadUninstallAliases()
    {
        var now = Environment.TickCount64;
        lock (CacheGate)
        {
            if (_uninstallCacheTick != 0 && now - _uninstallCacheTick < SlowIndexTtlMs) return _uninstallIndex;
        }
        var byExe = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byDir = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        void ReadRoot(RegistryKey hive, string subKeyPath)
        {
            try
            {
                using var root = hive.OpenSubKey(subKeyPath, writable: false);
                if (root is null) return;
                foreach (var subName in root.GetSubKeyNames().Take(2048))
                {
                    try
                    {
                        using var entry = root.OpenSubKey(subName, writable: false);
                        if (entry is null) continue;
                        var displayName = (entry.GetValue("DisplayName") as string)?.Trim();
                        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length < 2) continue;

                        if (entry.GetValue("DisplayIcon") is string rawIcon && !string.IsNullOrWhiteSpace(rawIcon))
                        {
                            var iconPath = TryExtractPathFromIconLocation(rawIcon);
                            if (iconPath.Length > 0)
                            {
                                if (iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                {
                                    byExe.TryAdd(iconPath, displayName);
                                }
                                RecordDirectory(byDir, Path.GetDirectoryName(iconPath), displayName);
                            }
                        }
                        if (entry.GetValue("InstallLocation") is string rawLoc && !string.IsNullOrWhiteSpace(rawLoc))
                        {
                            RecordDirectory(byDir, rawLoc, displayName);
                        }
                    }
                    catch (Exception exception) when (IsReadFailure(exception)) { }
                }
            }
            catch (Exception exception) when (IsReadFailure(exception)) { }
        }

        ReadRoot(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        ReadRoot(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        ReadRoot(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");

        var fresh = new PathAliasIndex(byExe, byDir);
        lock (CacheGate)
        {
            _uninstallIndex = fresh;
            _uninstallCacheTick = now;
        }
        return fresh;
    }

    private static PathAliasIndex ReadStartMenuAliases()
    {
        var now = Environment.TickCount64;
        PathAliasIndex current;
        bool stale;
        lock (CacheGate)
        {
            current = _startMenuIndex;
            stale = _startMenuCacheTick == 0 || now - _startMenuCacheTick >= SlowIndexTtlMs;
        }
        if (stale && Interlocked.CompareExchange(ref _startMenuRefreshing, 1, 0) == 0)
        {
            _ = Task.Run(RefreshStartMenuAliases);
        }
        return current;
    }

    private static void RefreshStartMenuAliases()
    {
        try
        {
            var byExe = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byDir = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
            };
            var visited = 0;
            foreach (var folder in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                         Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
                     })
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
                try
                {
                    foreach (var shortcut in Directory.EnumerateFiles(folder, "*.lnk", options))
                    {
                        if (++visited > 1024) break;
                        var shortcutName = Path.GetFileNameWithoutExtension(shortcut);
                        if (shortcutName.Length < 2 || DockShortcuts.IsSkippedShortcutName(shortcutName)) continue;
                        // Read only the stored shortcut target without probing File.Exists, so
                        // shortcuts pointing at offline network shares can never stall tray warmup.
                        var target = DockShortcuts.TryResolveShortcutTarget(shortcut);
                        if (string.IsNullOrWhiteSpace(target)
                            || target.StartsWith(@"\\", StringComparison.Ordinal)
                            || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                            || !Path.IsPathFullyQualified(target))
                        {
                            continue;
                        }
                        try
                        {
                            var fullPath = Path.GetFullPath(target);
                            var displayName = (AppDisplayNameRules.Normalize(shortcutName, fullPath) ?? shortcutName).Trim();
                            if (displayName.Length < 2) continue;
                            byExe.TryAdd(fullPath, displayName);
                            RecordDirectory(byDir, Path.GetDirectoryName(fullPath), displayName);
                        }
                        catch (Exception exception) when (IsReadFailure(exception)) { }
                    }
                }
                catch (Exception exception) when (IsReadFailure(exception)) { }
            }

            var fresh = new PathAliasIndex(byExe, byDir);
            lock (CacheGate)
            {
                _startMenuIndex = fresh;
                _startMenuCacheTick = Environment.TickCount64;
            }
        }
        finally
        {
            Volatile.Write(ref _startMenuRefreshing, 0);
        }
    }

    private static Dictionary<string, string> ReadAppModelAliases()
    {
        var now = Environment.TickCount64;
        lock (CacheGate)
        {
            if (_appModelCacheTick != 0 && now - _appModelCacheTick < SlowIndexTtlMs) return _appModelByRoot;
        }
        var fresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
                writable: false);
            if (root is not null)
            {
                foreach (var subName in root.GetSubKeyNames().Take(2048))
                {
                    try
                    {
                        using var pkg = root.OpenSubKey(subName, writable: false);
                        if (pkg is null) continue;
                        var rawRoot = pkg.GetValue("PackageRootFolder") as string;
                        var rawName = pkg.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(rawRoot) || string.IsNullOrWhiteSpace(rawName)) continue;
                        var dir = NormalizeDirectory(rawRoot);
                        if (dir.Length == 0 || !IsSafeAppInstallDirectory(dir)) continue;
                        fresh.TryAdd(dir, rawName.Trim());
                    }
                    catch (Exception exception) when (IsReadFailure(exception)) { }
                }
            }
        }
        catch (Exception exception) when (IsReadFailure(exception)) { }

        lock (CacheGate)
        {
            _appModelByRoot = fresh;
            _appModelCacheTick = now;
        }
        return fresh;
    }

    private static string? LookupPathAlias(PathAliasIndex index, string executablePath)
    {
        if (index.ByExecutablePath.TryGetValue(executablePath, out var exact)) return exact;
        var dir = Path.GetDirectoryName(executablePath);
        for (var depth = 0; depth < 3 && !string.IsNullOrEmpty(dir); depth++)
        {
            var normalized = NormalizeDirectory(dir);
            if (normalized.Length > 0 && index.ByInstallDirectory.TryGetValue(normalized, out var byDir) && byDir is not null)
            {
                return byDir;
            }
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static string? LookupAppModelDisplayName(Dictionary<string, string> appModelByRoot, string executablePath)
    {
        if (appModelByRoot.Count == 0) return null;
        var dir = Path.GetDirectoryName(executablePath);
        for (var depth = 0; depth < 4 && !string.IsNullOrEmpty(dir); depth++)
        {
            var normalized = NormalizeDirectory(dir);
            if (normalized.Length > 0 && appModelByRoot.TryGetValue(normalized, out var rawName))
            {
                return ResolveAppModelDisplayName(rawName);
            }
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static string? ResolveAppModelDisplayName(string rawName)
    {
        if (!rawName.StartsWith('@')) return rawName;
        if (IndirectStringCache.TryGetValue(rawName, out var cached)) return cached.Length > 0 ? cached : null;
        var resolved = "";
        try
        {
            var buffer = new StringBuilder(256);
            if (SHLoadIndirectString(rawName, buffer, (uint)buffer.Capacity, 0) == 0)
            {
                resolved = buffer.ToString().Trim();
            }
        }
        catch (Exception exception) when (IsReadFailure(exception)) { }
        if (IndirectStringCache.Count >= MaximumIndirectStringCacheEntries) IndirectStringCache.Clear();
        IndirectStringCache[rawName] = resolved;
        return resolved.Length > 0 ? resolved : null;
    }

    private static void RecordDirectory(Dictionary<string, string?> byDir, string? rawDir, string displayName)
    {
        if (string.IsNullOrWhiteSpace(rawDir)) return;
        var dir = NormalizeDirectory(rawDir);
        if (dir.Length == 0 || !IsSafeAppInstallDirectory(dir)) return;
        if (!byDir.TryGetValue(dir, out var existing))
        {
            byDir[dir] = displayName;
        }
        else if (existing is not null && !existing.Equals(displayName, StringComparison.OrdinalIgnoreCase))
        {
            byDir[dir] = null; // Ambiguous shared directory.
        }
    }

    private static string TryExtractPathFromIconLocation(string rawIcon)
    {
        var trimmed = rawIcon.Trim();
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1) trimmed = trimmed[1..endQuote].Trim();
        }
        var comma = trimmed.LastIndexOf(',');
        if (comma > 2 && int.TryParse(trimmed[(comma + 1)..].Trim(), out _))
        {
            trimmed = trimmed[..comma].Trim();
        }
        if (trimmed.Length < 3 || !Path.IsPathFullyQualified(trimmed)) return "";
        try { return Path.GetFullPath(trimmed); }
        catch (Exception exception) when (IsReadFailure(exception)) { return ""; }
    }

    private static string NormalizeDirectory(string rawDir)
    {
        var trimmed = rawDir.Trim().Trim('"').TrimEnd('\\', '/');
        if (trimmed.Length < 3 || !Path.IsPathFullyQualified(trimmed)) return "";
        try { return Path.GetFullPath(trimmed).TrimEnd('\\', '/'); }
        catch (Exception exception) when (IsReadFailure(exception)) { return ""; }
    }

    private static readonly Lazy<HashSet<string>> UnsafeInstallDirectories = new(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var normalized = NormalizeDirectory(path);
            if (normalized.Length > 0) set.Add(normalized);
        }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.System));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add(Path.GetTempPath());
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles)) Add(Path.Combine(programFiles, "WindowsApps"));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows))
        {
            Add(Path.Combine(windows, "Installer"));
            Add(Path.Combine(windows, "SystemApps"));
        }
        return set;
    });

    private static bool IsSafeAppInstallDirectory(string normalizedDir)
    {
        if (normalizedDir.Length <= 3) return false;
        var root = Path.GetPathRoot(normalizedDir)?.TrimEnd('\\', '/');
        if (string.Equals(normalizedDir, root, StringComparison.OrdinalIgnoreCase)) return false;
        return !UnsafeInstallDirectories.Value.Contains(normalizedDir);
    }

    private static bool IsReadFailure(Exception exception) => exception is IOException or UnauthorizedAccessException
        or SecurityException or ArgumentException or InvalidOperationException or NotSupportedException or COMException or FormatException;

    [DllImport("version.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFileVersionInfoSizeW(string fileName, out uint handle);

    [DllImport("version.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileVersionInfoW(string fileName, uint handle, uint length, byte[] data);

    [DllImport("version.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VerQueryValueW(nint block, string subBlock, out nint buffer, out uint length);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(string source, StringBuilder outBuffer, uint outBufferChars, nint reserved);
}

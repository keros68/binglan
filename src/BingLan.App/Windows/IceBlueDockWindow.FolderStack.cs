using System.IO;
using System.Windows;
using System.Windows.Input;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;
using Image = System.Windows.Controls.Image;

namespace BingLan.App.Windows;

/// <summary>
/// Folder stack: a plain click on a pinned folder lists its contents in the dock's popup
/// menu instead of opening Explorer. Read-only; the pinned folder and one level of
/// subfolders can be browsed (<see cref="DockFolderStackRules"/>). Reading runs off the
/// UI thread with a timeout so a slow or disconnected drive cannot freeze the dock, and
/// icons fill in afterwards through the shared launcher icon cache.
/// </summary>
public partial class IceBlueDockWindow
{
    private static readonly TimeSpan FolderStackReadTimeout = TimeSpan.FromSeconds(2);
    private const long FolderStackToggleMilliseconds = 400;

    private string? _folderStackClosedKey;
    private long _folderStackClosedAt;
    private int _folderStackLoading;

    // NotFolder: a file or a missing target, opened the usual way so its own messages apply.
    private sealed record FolderStackRead(bool NotFolder, LauncherDirectoryListing? Listing);

    /// <summary>
    /// Handles a plain click on a path pin as a folder stack. Returns false when the pin
    /// is not a candidate, so the caller opens it the usual way.
    /// </summary>
    private bool TryOpenFolderStack(DockItem item, UIElement anchor)
    {
        // The popup menu takes no arrow keys or Enter, so keyboard activation opens the folder directly.
        if (item.Pinned is not { } pin || !DockFolderStackRules.MayOpenAsStack(pin)
            || InputManager.Current.MostRecentInputDevice is KeyboardDevice)
        {
            return false;
        }
        // The press on the pin already closed its open stack; this click must not reopen it.
        if (string.Equals(_folderStackClosedKey, item.Key, StringComparison.Ordinal)
            && Environment.TickCount64 - _folderStackClosedAt < FolderStackToggleMilliseconds)
        {
            _folderStackClosedKey = null;
            return true;
        }
        _ = OpenFolderStackAsync(item, anchor, pin.TargetPath!, []);
        return true;
    }

    private async Task OpenFolderStackAsync(DockItem item, UIElement anchor, string path, IReadOnlyList<string> parents)
    {
        var (generation, token) = BeginInvocation();
        CloseActionHint();
        FolderStackRead? read;
        // Not disposed here: the read can outlive this method after a timeout, and it still
        // reads the token. The source holds no timer, so leaving it to the collector is safe.
        var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var readToken = readCts.Token;
        // Between two levels no menu is open; keep a smart-hidden dock shown meanwhile.
        // A count, so a superseded read finishing late does not end a newer one's hold.
        _folderStackLoading++;
        try
        {
            read = await Task.Run(() => ReadFolderStack(path, readToken), readToken)
                .WaitAsync(FolderStackReadTimeout, token);
        }
        catch (TimeoutException)
        {
            readCts.Cancel();
            read = null;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _folderStackLoading--;
        }
        if (!IsInvocationCurrent(generation) || !anchor.IsVisible)
        {
            return;
        }

        // A slow location says so and leaves the choice to the user. The path could be a file
        // as well as a folder, so the button opens it the usual way: a file with its program,
        // a folder in Explorer.
        if (read is null)
        {
            var name = parents.Count == 0 ? DisplayNameOf(item) : Path.GetFileName(path);
            ShowActionHint($"“{name}”读取较慢，未列出内容", anchor, "直接打开", () => OpenFolderStackEntry(path, anchor));
            return;
        }
        if (read.NotFolder)
        {
            if (parents.Count == 0)
            {
                InvokeFromButton(item, anchor);
            }
            else
            {
                OpenFolderStackEntry(path, anchor);
            }
            return;
        }
        if (read.Listing is not { Error: null } listing)
        {
            ShowActionHint(
                read.Listing?.Error ?? "文件夹暂时无法访问",
                anchor,
                "在资源管理器中打开",
                () => OpenFolderStackEntry(path, anchor));
            return;
        }

        ShowFolderStackMenu(item, anchor, path, parents, listing);
    }

    private static FolderStackRead ReadFolderStack(string path, CancellationToken token) =>
        Directory.Exists(path)
            ? new FolderStackRead(NotFolder: false, LauncherFileCatalog.ReadDirectoryEntries(path, token))
            : new FolderStackRead(NotFolder: true, Listing: null);

    private void ShowFolderStackMenu(
        DockItem item,
        UIElement anchor,
        string path,
        IReadOnlyList<string> parents,
        LauncherDirectoryListing listing)
    {
        var level = parents.Count;
        var menu = CreateMenu(anchor, InwardMenuPlacement(CurrentEdge));
        if (level > 0)
        {
            var parent = parents[^1];
            menu.AddItem("‹ 返回", () => _ = OpenFolderStackAsync(item, anchor, parent, parents.Take(level - 1).ToArray()));
        }
        menu.AddItem("在资源管理器中打开", () => OpenFolderStackEntry(path, anchor));
        menu.AddSeparator();

        var entries = listing.Entries;
        if (entries.Count == 0)
        {
            menu.AddItem("空文件夹", static () => { });
        }

        var pendingIcons = new List<(LauncherPanelEntry Entry, string Key, Image Image)>();
        var browseInto = DockFolderStackRules.CanBrowseInto(level);
        var childParents = parents.Append(path).ToArray();
        foreach (var entry in entries.Take(DockFolderStackRules.VisibleCount(entries.Count)))
        {
            var entryPath = entry.Candidate.Path;
            var isFolder = entry.Candidate.Kind == TopBarSearchItemKind.Folder;
            Action action = isFolder && browseInto
                ? () => _ = OpenFolderStackAsync(item, anchor, entryPath, childParents)
                : () => OpenFolderStackEntry(entryPath, anchor);
            var label = isFolder && browseInto ? entry.Candidate.DisplayName + "  ›" : entry.Candidate.DisplayName;
            var iconKey = LauncherPanelWindow.IconIdentity(entry);
            var cached = LauncherIconCache.TryGet(iconKey, out var cachedIcon) ? cachedIcon : null;
            if (menu.AddItem(label, action, cached, reserveIcon: true) is { } image && cached is null)
            {
                pendingIcons.Add((entry, iconKey, image));
            }
        }
        if (DockFolderStackRules.HasMore(entries.Count, listing.Truncated))
        {
            menu.AddSeparator();
            menu.AddItem("在资源管理器中查看全部", () => OpenFolderStackEntry(path, anchor));
        }

        var iconCts = new CancellationTokenSource();
        menu.Closed += (_, _) =>
        {
            iconCts.Cancel();
            // Only a press on this same pin closes the stack for good; the click that follows
            // that press is then ignored. Esc or a click elsewhere leaves the next click alone.
            if (Mouse.LeftButton == MouseButtonState.Pressed && anchor.IsMouseOver)
            {
                _folderStackClosedKey = item.Key;
                _folderStackClosedAt = Environment.TickCount64;
            }
        };
        menu.IsOpen = true;
        foreach (var pending in pendingIcons)
        {
            _ = LoadFolderStackIconAsync(pending.Entry, pending.Key, pending.Image, iconCts.Token);
        }
    }

    private static async Task LoadFolderStackIconAsync(
        LauncherPanelEntry entry,
        string iconKey,
        Image image,
        CancellationToken token)
    {
        try
        {
            var icon = await LauncherIconCache.GetOrLoadAsync(
                iconKey,
                () => LauncherPanelWindow.ExtractIconGuardedAsync(entry, iconKey, entry.Candidate.DisplayName, token));
            if (!token.IsCancellationRequested && icon is not null)
            {
                image.Source = icon;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Opens a folder in Explorer or a file with its default program, like a path pin.
    private async void OpenFolderStackEntry(string path, UIElement anchor)
    {
        if (DockPinRules.CreateFromPath(path) is not { } pin)
        {
            return;
        }
        ReportWithAnchor(await WindowCommandService.LaunchAsync(pin), anchor);
    }
}

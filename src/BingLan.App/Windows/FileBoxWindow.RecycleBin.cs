using System.Collections.Specialized;
using BingLan.App.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Keeps a mapped Recycle Bin tile's icon in step with the bin: Windows draws it full or empty,
/// and the cached icon would otherwise stay full after the bin is emptied. Listens only while
/// the shown tab holds a Recycle Bin tile.
/// </summary>
public partial class FileBoxWindow
{
    private IDisposable? _recycleBinWatch;

    private void InitializeRecycleBinWatch()
    {
        _items.CollectionChanged += OnItemsChangedForRecycleBin;
        UpdateRecycleBinWatch();
    }

    private void OnItemsChangedForRecycleBin(object? sender, NotifyCollectionChangedEventArgs e) =>
        UpdateRecycleBinWatch();

    private void UpdateRecycleBinWatch()
    {
        var needed = !IsClosingOrClosed && _items.Any(IsRecycleBinTile);
        if (needed && _recycleBinWatch is null)
        {
            _recycleBinWatch = RecycleBinChangeWatcher.Subscribe(OnRecycleBinChanged);
        }
        else if (!needed && _recycleBinWatch is not null)
        {
            _recycleBinWatch.Dispose();
            _recycleBinWatch = null;
        }
    }

    private async void OnRecycleBinChanged()
    {
        var tiles = _items.Where(IsRecycleBinTile).ToArray();
        if (tiles.Length > 0)
        {
            await ProbeTilesAsync(tiles, loadMissingIcons: true, forceReloadIcon: true);
        }
    }

    private void DisposeRecycleBinWatch()
    {
        _items.CollectionChanged -= OnItemsChangedForRecycleBin;
        _recycleBinWatch?.Dispose();
        _recycleBinWatch = null;
    }

    private static bool IsRecycleBinTile(FileTile tile) =>
        string.Equals(tile.Path, RecycleBinEntry, StringComparison.OrdinalIgnoreCase);
}

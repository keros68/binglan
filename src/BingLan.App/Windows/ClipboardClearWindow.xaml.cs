using System.Windows;
using System.Windows.Input;
using BingLan.App.Services;

namespace BingLan.App.Windows;

/// <summary>
/// The 清空 (clear-all) confirmation in the clipboard panel's dark
/// colours: ordinary entries always go; the two keepsake classes —
/// favourites and pins — survive unless the owner ticks them in
/// (both unticked by default, EcoPaste's delete_favorites /
/// delete_pinned model). Every clear entry point — the shared
/// view's footer and "…" menu, the desktop card, the settings
/// page — routes through <see cref="Run"/> so the question is asked
/// identically everywhere.
/// </summary>
public partial class ClipboardClearWindow : Window
{
    internal ClipboardClearWindow(int favoriteCount, int pinnedCount)
    {
        InitializeComponent();
        IncludeFavoritesCheckBox.Content = $"同时删除收藏（{favoriteCount} 条）";
        IncludeFavoritesCheckBox.IsEnabled = favoriteCount > 0;
        IncludePinnedCheckBox.Content = $"同时删除置顶（{pinnedCount} 条）";
        IncludePinnedCheckBox.IsEnabled = pinnedCount > 0;
    }

    /// <summary>Whether the owner ticked 同时删除收藏 (read after the dialog confirms).</summary>
    internal bool IncludeFavoritesChecked => IncludeFavoritesCheckBox.IsChecked == true;

    /// <summary>Whether the owner ticked 同时删除置顶 (read after the dialog confirms).</summary>
    internal bool IncludePinnedChecked => IncludePinnedCheckBox.IsChecked == true;

    /// <summary>
    /// Asks, and on confirmation clears through the service. Returns
    /// false when the owner cancelled and nothing was cleared.
    /// </summary>
    internal static bool Run(Window? owner, ClipboardHistoryService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var favoriteCount = service.Entries.Count(entry => entry.IsFavorite);
        var pinnedCount = service.Entries.Count(entry => entry.IsPinned);
        var window = new ClipboardClearWindow(favoriteCount, pinnedCount)
        {
            Owner = owner
        };
        if (window.ShowDialog() != true)
        {
            return false;
        }
        service.Clear(
            window.IncludeFavoritesCheckBox.IsChecked == true,
            window.IncludePinnedCheckBox.IsChecked == true);
        return true;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

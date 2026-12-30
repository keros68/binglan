using System.Windows;
using System.Windows.Controls;

namespace BingLan.App.Windows;

public partial class LauncherPanelWindow
{
    private PanelRow? _movingFavorite;
    private long _lastPinnedScroll;

    private void AddPinnedAppMenu(ContextMenu menu, PanelRow row)
    {
        var pinned = _preferences.IsIndependentFavorite(row.Keys);
        var toggle = new MenuItem { Header = pinned ? "从总览卡取消固定" : "固定到总览卡" };
        toggle.Click += (_, _) => ToggleIndependentFavorite(row);
        menu.Items.Add(toggle);
        if (!IsPinnedPage || !pinned) return;

        var index = _rows.IndexOf(row);
        AddMove("前移一位", index - 1);
        AddMove("后移一位", index + 1);

        void AddMove(string label, int destination)
        {
            var target = _rows.ElementAtOrDefault(destination);
            var move = new MenuItem { Header = label, IsEnabled = target is not null };
            if (target is not null) move.Click += (_, _) => MovePinnedApp(row, target);
            menu.Items.Add(move);
        }
    }

    private bool MovePinnedApp(PanelRow source, PanelRow target)
    {
        if (!IsPinnedPage || _closed || _dismissing || _saveOrganizer is null
            || !_rows.Contains(source) || !_rows.Contains(target)
            || !_preferences.MoveFavorite(source.Keys, target.Keys)) return false;

        _saveOrganizer();
        ResultsList.SelectedItem = source;
        Render(_unfilteredRows, preserveSelection: true);
        return true;
    }

    private void DragPinnedApp(PanelRow row)
    {
        if (_saveOrganizer is null || _rows.Count < 2 || !_rows.Contains(row)) return;
        _movingFavorite = row;
        try
        {
            // Internal reorder only. Never expose a file drop or the app's path.
            var marker = new DataObject("BingLan.LauncherPinnedApp", "move");
            DragDrop.DoDragDrop(ResultsList, marker, DragDropEffects.Move);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
        finally
        {
            _movingFavorite = null;
            if (IsPinnedPage && !_closed && !_dismissing && _rows.Contains(row))
                ResultsList.SelectedItem = row;
        }
    }

    private void OnPinnedDragOver(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.Effects = DragDropEffects.None;
        if (!IsPinnedPage || _movingFavorite is not { } source) return;

        var y = args.GetPosition(ResultsList).Y;
        var now = Environment.TickCount64;
        if (now - _lastPinnedScroll >= 65 && (y < 24 || y > ResultsList.ActualHeight - 24))
        {
            _lastPinnedScroll = now;
            if (y < 24) ResultViewport?.LineUp();
            else ResultViewport?.LineDown();
        }

        var target = FindItem(args.OriginalSource as DependencyObject)?.DataContext as PanelRow;
        ResultsList.Tag = true;
        ResultsList.SelectedItem = target;
        if (target is not null && target != source) args.Effects = DragDropEffects.Move;
    }

    private void OnPinnedDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.Effects = _movingFavorite is { } source
            && FindItem(args.OriginalSource as DependencyObject)?.DataContext is PanelRow target
            && MovePinnedApp(source, target) ? DragDropEffects.Move : DragDropEffects.None;
    }
}

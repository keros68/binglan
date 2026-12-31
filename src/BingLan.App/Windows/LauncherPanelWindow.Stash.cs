using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class LauncherPanelWindow
{
    internal LauncherFileStash? FileStash { get; init; }

    private void UpdateStashButton()
    {
        StashButton.Visibility = FileStash is null ? Visibility.Collapsed : Visibility.Visible;
        if (FileStash is null) return;
        StashButton.Content = FileStash.Paths.Count == 0 ? UiText.Get("StashEmpty") : UiText.Format("Stash", FileStash.Paths.Count);
        StashButton.ToolTip = UiText.Get("StashHelp");
    }

    private bool AddStashPaths(IEnumerable<string> paths)
    {
        if (FileStash is null) return false;
        var (added, skipped) = FileStash.Add(paths);
        UpdateStashButton();
        SetStatusText(skipped == 0
            ? UiText.Format("StashAdded", added)
            : string.Format(UiText.Get("StashSkipped"), added, skipped, LauncherFileStash.MaximumItems));
        return added > 0;
    }

    private void OnStashDragOver(object sender, DragEventArgs args)
    {
        args.Effects = FileStash is not null && (args.AllowedEffects & DragDropEffects.Copy) != 0
            && args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private void OnStashDrop(object sender, DragEventArgs args)
    {
        args.Effects = DragDropEffects.None;
        if (FileStash is not null && (args.AllowedEffects & DragDropEffects.Copy) != 0
            && args.Data.GetData(DataFormats.FileDrop) is string[] paths && AddStashPaths(paths))
        {
            args.Effects = DragDropEffects.Copy;
        }
        args.Handled = true;
    }

    private void CopyStashPaths(string[] paths)
    {
        if (paths.Length == 0) return;
        try
        {
            Clipboard.SetDataObject(BuildFilesCopyDataObject(paths), true);
            SetStatusText(UiText.Format("StashCopied", paths.Length));
        }
        catch (System.Runtime.InteropServices.ExternalException) { SetStatusText(UiText.Get("ClipboardError")); }
    }

    private void OnStashClick(object sender, RoutedEventArgs args)
    {
        if (FileStash is null) return;
        _menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        var menu = new ContextMenu { MaxHeight = 420, MaxWidth = 600 };
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var add = new MenuItem { Header = UiText.Get("StashPick") };
        add.Click += (_, _) =>
        {
            _modalDialogOpen = true;
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, AddToRecent = false, Title = UiText.Get("StashAdd") };
                if (dialog.ShowDialog(this) == true) AddStashPaths(dialog.FileNames);
            }
            finally { _modalDialogOpen = false; }
        };
        menu.Items.Add(add);
        var dragAll = new MenuItem { Header = UiText.Get("StashDragAll"), IsEnabled = FileStash.Paths.Count > 0 };
        WireStashDrag(dragAll, () => FileStash.Paths.ToArray());
        dragAll.Click += (_, _) => CopyStashPaths(FileStash.Paths.ToArray());
        menu.Items.Add(dragAll);
        var copy = new MenuItem { Header = UiText.Get("StashCopy"), IsEnabled = false, StaysOpenOnClick = true };
        copy.Click += (_, _) => CopyStashPaths(selected.ToArray());
        menu.Items.Add(copy);
        var remove = new MenuItem { Header = UiText.Get("StashRemove"), IsEnabled = false };
        remove.Click += (_, _) => { FileStash.Remove(selected); UpdateStashButton(); };
        menu.Items.Add(remove);
        var clear = new MenuItem { Header = UiText.Get("StashClear"), IsEnabled = FileStash.Paths.Count > 0 };
        clear.Click += (_, _) => { FileStash.Clear(); UpdateStashButton(); };
        menu.Items.Add(clear);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = UiText.Get("StashMenuHint"), IsEnabled = false });
        foreach (var path in FileStash.Paths)
        {
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            var item = new MenuItem
            {
                Header = new TextBlock
                {
                    Text = name.Length == 0 ? path : $"{name}  ·  {Path.GetDirectoryName(path)}",
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                ToolTip = path, IsCheckable = true, StaysOpenOnClick = true
            };
            item.Checked += (_, _) => { selected.Add(path); remove.IsEnabled = copy.IsEnabled = true; };
            item.Unchecked += (_, _) => { selected.Remove(path); remove.IsEnabled = copy.IsEnabled = selected.Count > 0; };
            WireStashDrag(item, () => selected.Contains(path) ? selected.ToArray() : [path]);
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => { if (_menu == menu) _menu = null; };
        menu.PlacementTarget = StashButton;
        menu.Placement = PlacementMode.Bottom;
        _menu = menu;
        menu.IsOpen = true;
    }

    private void WireStashDrag(MenuItem item, Func<string[]> readPaths)
    {
        Point? start = null;
        item.PreviewMouseLeftButtonDown += (_, args) => start = args.GetPosition(item);
        item.PreviewMouseLeftButtonUp += (_, _) => start = null;
        item.PreviewMouseMove += (_, args) =>
        {
            if (args.LeftButton != MouseButtonState.Pressed) start = null;
            if (start is not { } origin) return;
            var current = args.GetPosition(item);
            if (Math.Abs(current.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(current.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            var paths = readPaths();
            if (paths.Length == 0) return;
            _menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
            args.Handled = true;
            var effect = DragFilePathsOut(StashButton, paths, DragDropEffects.Copy);
            if (!_closed && !_dismissing && effect == DragDropEffects.None)
                SetStatusText(UiText.Get("StashRejected"));
        };
    }
}

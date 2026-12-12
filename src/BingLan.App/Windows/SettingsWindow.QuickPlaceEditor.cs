using System.IO;
using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private sealed record QuickPlaceRow(string Glyph, string Name, string Target);

    private void ReloadQuickPlaces()
    {
        _quickPlaces = GetActiveQuickPlaces()
            .Select(item => new QuickPlaceState { Icon = item.Icon, Name = item.Name, Target = item.Target })
            .ToList();
        ShowQuickPlaces(0);
    }

    private void ShowQuickPlaces(int select)
    {
        QuickPlaceList.ItemsSource = _quickPlaces
            .Select(item => new QuickPlaceRow(QuickPlaceRules.GetIcon(item.Icon).Glyph, item.Name, DescribeTarget(item.Target)))
            .ToList();
        QuickPlaceIconPicker.ItemsSource ??= QuickPlaceRules.Icons;
        QuickPlaceList.SelectedIndex = _quickPlaces.Count == 0 ? -1 : Math.Clamp(select, 0, _quickPlaces.Count - 1);
        LoadQuickPlaceEditor();
    }

    private static string DescribeTarget(string target) => target switch
    {
        "" => "（还没有选择位置）",
        _ when target.StartsWith(QuickPlaceRules.KnownPrefix, StringComparison.OrdinalIgnoreCase) =>
            $"系统{QuickPlaceRules.GetIcon(target[QuickPlaceRules.KnownPrefix.Length..]).Name}文件夹",
        _ when target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) => "系统位置",
        _ => target
    };

    private QuickPlaceState? SelectedQuickPlace =>
        QuickPlaceList.SelectedIndex is var index && index >= 0 && index < _quickPlaces.Count ? _quickPlaces[index] : null;

    private void LoadQuickPlaceEditor()
    {
        _loadingQuickPlace = true;
        var item = SelectedQuickPlace;
        QuickPlaceEditor.IsEnabled = item is not null;
        QuickPlaceIconPicker.SelectedItem = item is null ? null : QuickPlaceRules.GetIcon(item.Icon);
        QuickPlaceNameEditor.Text = item?.Name ?? string.Empty;
        QuickPlaceTargetEditor.Text = item is null || item.Target.StartsWith(QuickPlaceRules.KnownPrefix, StringComparison.OrdinalIgnoreCase)
            || item.Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
            ? DescribeTarget(item?.Target ?? string.Empty)
            : item.Target;
        _loadingQuickPlace = false;
    }

    private void SaveQuickPlaces()
    {
        var index = QuickPlaceList.SelectedIndex;
        SaveActiveQuickPlaces(_quickPlaces
            .Select(item => new QuickPlaceState { Icon = item.Icon, Name = item.Name, Target = item.Target })
            .ToList());
        ShowQuickPlaces(index);
        ComponentSettingsStatusText.Text = "快捷入口已更新";
    }

    private void QuickPlaceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingQuickPlace)
        {
            LoadQuickPlaceEditor();
        }
    }

    private void QuickPlaceIcon_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingQuickPlace || SelectedQuickPlace is not { } item || QuickPlaceIconPicker.SelectedItem is not QuickPlaceIcon icon)
        {
            return;
        }
        item.Icon = icon.Key;
        SaveQuickPlaces();
    }

    private void QuickPlaceName_Commit(object sender, RoutedEventArgs e)
    {
        if (_loadingQuickPlace || SelectedQuickPlace is not { } item || item.Name == QuickPlaceNameEditor.Text.Trim())
        {
            return;
        }
        item.Name = QuickPlaceNameEditor.Text.Trim();
        SaveQuickPlaces();
    }

    // A typed path replaces the location; the friendly text shown for a system place is
    // left alone.
    private void QuickPlaceTarget_Commit(object sender, RoutedEventArgs e)
    {
        var text = QuickPlaceTargetEditor.Text.Trim().Trim('"');
        if (_loadingQuickPlace || SelectedQuickPlace is not { } item || text.Length == 0
            || text == item.Target || text == DescribeTarget(item.Target))
        {
            return;
        }
        item.Target = text;
        SaveQuickPlaces();
    }

    private void QuickPlaceEditor_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }
        if (ReferenceEquals(sender, QuickPlaceNameEditor))
        {
            QuickPlaceName_Commit(sender, e);
        }
        else
        {
            QuickPlaceTarget_Commit(sender, e);
        }
        e.Handled = true;
    }

    private void QuickPlaceChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedQuickPlace is not { } item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择快捷入口打开的文件夹" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        SetQuickPlaceTarget(item, dialog.FolderName, Path.GetFileName(dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar)));
    }

    private void QuickPlaceChooseFile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedQuickPlace is not { } item)
        {
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择快捷入口打开的程序或文件",
            Filter = "程序 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*",
            DereferenceLinks = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        var name = Path.GetExtension(dialog.FileName).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? BingLan.App.Dock.DockAppResolver.GetFileDescription(dialog.FileName) ?? Path.GetFileNameWithoutExtension(dialog.FileName)
            : Path.GetFileNameWithoutExtension(dialog.FileName);
        SetQuickPlaceTarget(item, dialog.FileName, name);
    }

    // A new icon takes the chosen item's name; a named one keeps the name it was given.
    private void SetQuickPlaceTarget(QuickPlaceState item, string target, string name)
    {
        if (item.Target.Length == 0 && name.Length > 0)
        {
            item.Name = name[..Math.Min(name.Length, QuickPlaceRules.MaximumNameLength)];
        }
        item.Target = target;
        SaveQuickPlaces();
    }

    private void QuickPlaceAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_quickPlaces.Count >= QuickPlaceRules.MaximumItems)
        {
            ComponentSettingsStatusText.Text = $"快捷入口最多 {QuickPlaceRules.MaximumItems} 个";
            return;
        }
        _quickPlaces.Add(new QuickPlaceState { Icon = QuickPlaceRules.FolderIcon, Name = "新入口", Target = string.Empty });
        ShowQuickPlaces(_quickPlaces.Count - 1);
        ComponentSettingsStatusText.Text = "选择图标，再用“选文件夹…”或“选程序或文件…”指定位置";
    }

    private void QuickPlaceRemove_Click(object sender, RoutedEventArgs e)
    {
        if (QuickPlaceList.SelectedIndex is var index and >= 0 && index < _quickPlaces.Count)
        {
            _quickPlaces.RemoveAt(index);
            SaveQuickPlaces();
            ShowQuickPlaces(index);
        }
    }

    private void QuickPlaceUp_Click(object sender, RoutedEventArgs e) => MoveQuickPlace(-1);

    private void QuickPlaceDown_Click(object sender, RoutedEventArgs e) => MoveQuickPlace(1);

    private void MoveQuickPlace(int offset)
    {
        var index = QuickPlaceList.SelectedIndex;
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _quickPlaces.Count)
        {
            return;
        }
        ReorderQuickPlace(index, target);
    }

    private void QuickPlaceReset_Click(object sender, RoutedEventArgs e)
    {
        _quickPlaces = QuickPlaceRules.CreateDefaults();
        SaveQuickPlaces();
        ShowQuickPlaces(0);
    }
}

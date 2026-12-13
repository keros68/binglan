using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;
using BingLan.Core.Services;
using CheckBox = System.Windows.Controls.CheckBox;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void LoadFileBoxViewMode(FileBoxWindow? box)
    {
        FileBoxViewModePanel.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        if (box is null)
        {
            return;
        }

        _loadingViewMode = true;
        try
        {
            var list = box.State.ViewMode == FileBoxViewMode.List;
            FileBoxTilesRadio.IsChecked = !list;
            FileBoxListRadio.IsChecked = list;
            SelectIconSize(FileBoxIconSizeComboBox, box.State.IconSize);
            FileBoxCompactTitleCheckBox.IsChecked = box.State.CompactTitle;
            FileBoxAutoCollapseCheckBox.IsChecked = box.State.AutoCollapse;
            FileBoxHoverExpandCheckBox.IsChecked = box.State.HoverExpand;
            FileBoxHoverExpandCheckBox.IsEnabled = !box.IsEdgeDocked;
            FileBoxExpandUpwardCheckBox.IsChecked = box.State.ExpandUpward;
            FileBoxExpandUpwardCheckBox.IsEnabled = !box.IsEdgeDocked;
            FileBoxAutoCollapseDelayRow.Visibility = box.State.AutoCollapse ? Visibility.Visible : Visibility.Collapsed;
            var delaySeconds = FileBoxAutoCollapseRules.CoerceDelaySeconds(box.State.AutoCollapseDelaySeconds);
            FileBoxAutoCollapseDelayComboBox.SelectedItem = FileBoxAutoCollapseDelayComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is string tag
                    && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var option)
                    && Math.Abs(option - delaySeconds) < 0.001d)
                ?? FileBoxAutoCollapseDelayComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == "5");

            FileBoxHideWhenIdleRow.Visibility = box.IsUnclaimedDesktop ? Visibility.Collapsed : Visibility.Visible;
            FileBoxHideWhenIdleCheckBox.IsChecked = box.State.HideWhenIdle;
            FileBoxHideWhenIdleCheckBox.IsEnabled = !box.IsEdgeDocked;
            FileBoxIdleHideDelayRow.Visibility = box.State.HideWhenIdle && !box.IsEdgeDocked
                ? Visibility.Visible
                : Visibility.Collapsed;
            var hideDelaySeconds = FileBoxHoverRevealRules.CoerceDelaySeconds(box.State.IdleHideDelaySeconds);
            FileBoxIdleHideDelayComboBox.SelectedItem = FileBoxIdleHideDelayComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is string tag
                    && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var option)
                    && Math.Abs(option - hideDelaySeconds) < 0.001d)
                ?? FileBoxIdleHideDelayComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == "0.5");

            FileBoxEdgeDockCheckBox.IsChecked = box.IsEdgeDocked;
            FileBoxEdgeDockCheckBox.IsEnabled = _maintenance.ToggleFileBoxEdgeDock is not null;

            FileBoxGroupTabsRow.Visibility = box.IsGrouped ? Visibility.Visible : Visibility.Collapsed;
            FileBoxGroupTabsRow.Header = box.IsSectionLayout ? "分组分区" : "组合标签页";
            FileBoxDetachTabButton.Content = box.IsSectionLayout ? "移出此分区" : "移出此页";
            FileBoxSectionLayoutRow.Visibility = box.IsGrouped ? Visibility.Visible : Visibility.Collapsed;
            FileBoxSectionLayoutCheckBox.IsChecked = box.IsSectionLayout;
            // Sections have no tab strip, so hover switching does not apply to them.
            FileBoxHoverSwitchTabsRow.Visibility = box.IsGrouped && !box.IsSectionLayout ? Visibility.Visible : Visibility.Collapsed;
            FileBoxHoverSwitchTabsCheckBox.IsChecked = box.State.HoverSwitchTabs;
            FileBoxGroupTabComboBox.Items.Clear();
            if (box.IsGrouped)
            {
                ComboBoxItem? selectedTabItem = null;
                foreach (var tab in box.Tabs.OrderBy(t => t.TabOrder))
                {
                    var item = new ComboBoxItem
                    {
                        Content = tab.Title,
                        Tag = tab.Id
                    };
                    FileBoxGroupTabComboBox.Items.Add(item);
                    if (tab.Id == box.State.Id)
                    {
                        selectedTabItem = item;
                    }
                }
                FileBoxGroupTabComboBox.SelectedItem = selectedTabItem ?? FileBoxGroupTabComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
            }

            var previousMergeTarget = (FileBoxMergeTargetComboBox.SelectedItem as ComboBoxItem)?.Tag as FileBoxWindow;
            FileBoxMergeTargetComboBox.Items.Clear();
            ComboBoxItem? restoredMergeTargetItem = null;
            if (!box.IsEdgeDocked && !box.IsUnclaimedDesktop && !box.IsFolderView)
            {
                foreach (var other in GetActiveScreenWindows().OfType<FileBoxWindow>())
                {
                    if (ReferenceEquals(other, box) || !other.IsVisible || other.IsEdgeDocked || other.IsUnclaimedDesktop
                        || other.IsFolderView)
                    {
                        continue;
                    }
                    var mergeItem = new ComboBoxItem
                    {
                        Content = FileBoxGroupRules.FormatGroupDisplayTitle(other.Tabs, other.State.Id),
                        Tag = other
                    };
                    FileBoxMergeTargetComboBox.Items.Add(mergeItem);
                    if (ReferenceEquals(other, previousMergeTarget))
                    {
                        restoredMergeTargetItem = mergeItem;
                    }
                }
            }
            var canMerge = FileBoxMergeTargetComboBox.Items.Count > 0 && _maintenance.MergeFileBoxes is not null;
            FileBoxMergeIntoRow.Visibility = canMerge ? Visibility.Visible : Visibility.Collapsed;
            if (canMerge)
            {
                if (restoredMergeTargetItem is not null)
                {
                    FileBoxMergeTargetComboBox.SelectedItem = restoredMergeTargetItem;
                }
                else
                {
                    FileBoxMergeTargetComboBox.SelectedIndex = 0;
                }
            }
        }
        finally
        {
            _loadingViewMode = false;
        }
    }

    private void FileBoxEdgeDock_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (_maintenance.ToggleFileBoxEdgeDock is not { } toggle)
        {
            return;
        }

        var enabled = FileBoxEdgeDockCheckBox.IsChecked == true;
        var applied = toggle(box, enabled);
        LoadFileBoxViewMode(box);
        ComponentSettingsStatusText.Text = !applied
            ? $"“{box.State.Title}”当前无法切换贴边隐藏"
            : enabled
                ? $"“{box.State.Title}”已开启贴边隐藏，鼠标移到屏幕外侧边即可滑出"
                : $"“{box.State.Title}”已取消贴边隐藏并回到桌面";
    }

    private void FileBoxHideWhenIdle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxHideWhenIdleCheckBox.IsChecked == true;
        box.SetHideWhenIdle(enabled);
        FileBoxIdleHideDelayRow.Visibility = enabled && !box.IsEdgeDocked ? Visibility.Visible : Visibility.Collapsed;
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启平时全透明，鼠标移入即显示"
            : $"“{box.State.Title}”已恢复常显";
    }

    private void FileBoxIdleHideDelay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (FileBoxIdleHideDelayComboBox?.SelectedItem is ComboBoxItem { Tag: string tag }
            && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            box.SetIdleHideDelay(seconds);
            ComponentSettingsStatusText.Text =
                $"“{box.State.Title}”移出后隐藏延迟已设为 {FileBoxHoverRevealRules.FormatShortDelay(seconds)}";
        }
    }

    private void FileBoxGroupTab_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode
            || _selectedComponentEntry?.Window is not FileBoxWindow box
            || FileBoxGroupTabComboBox?.SelectedItem is not ComboBoxItem { Tag: Guid tabId })
        {
            return;
        }

        if (box.SwitchActiveTab(tabId))
        {
            LoadFileBoxViewMode(box);
            LoadFileBoxCollect(box);
            UpdateSelectedWidgetHeaderBarState(_selectedComponentEntry);
            UpdateComponentEntryNameInList(box, GetWidgetListDisplayName(box));
        }
    }

    private void FileBoxSectionLayout_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box || !box.IsGrouped)
        {
            return;
        }

        var sections = FileBoxSectionLayoutCheckBox.IsChecked == true;
        box.SetGroupLayout(sections ? FileBoxGroupLayout.Sections : FileBoxGroupLayout.Tabs);
        FileBoxGroupTabsRow.Header = sections ? "分组分区" : "组合标签页";
        FileBoxDetachTabButton.Content = sections ? "移出此分区" : "移出此页";
        FileBoxHoverSwitchTabsRow.Visibility = sections ? Visibility.Collapsed : Visibility.Visible;
        ComponentSettingsStatusText.Text = sections ? "已改为分区显示" : "已改为标签页显示";
    }

    private void FileBoxHoverSwitchTabs_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxHoverSwitchTabsCheckBox.IsChecked == true;
        box.SetHoverSwitchTabs(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? "已开启悬停标签自动切换"
            : "已改为点击标签切换";
    }

    private void FileBoxDetachTab_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not FileBoxWindow box
            || !box.IsGrouped
            || _maintenance.DetachFileBoxTab is not { } detach)
        {
            return;
        }

        var detachedTitle = box.State.Title;
        detach(box, box.State);
        ComponentSettingsStatusText.Text = $"已将“{detachedTitle}”移出为独立文件收纳盒";
    }

    private void FileBoxSplitGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not FileBoxWindow box
            || !box.IsGrouped
            || _maintenance.SplitFileBoxGroup is not { } split)
        {
            return;
        }

        split(box);
        ComponentSettingsStatusText.Text = "已拆分为独立文件收纳盒";
    }

    private void FileBoxMerge_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Window is not FileBoxWindow source
            || FileBoxMergeTargetComboBox?.SelectedItem is not ComboBoxItem { Tag: FileBoxWindow target }
            || _maintenance.MergeFileBoxes is not { } merge)
        {
            return;
        }

        var merged = merge(source, target);
        if (merged is not null)
        {
            ComponentSettingsStatusText.Text = $"已合并到“{merged.State.Title}”分组收纳盒";
        }
    }

    private void FileBoxAutoCollapse_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxAutoCollapseCheckBox.IsChecked == true;
        box.SetAutoCollapse(enabled);
        FileBoxAutoCollapseDelayRow.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        var delayText = FileBoxAutoCollapseRules.FormatShortDelay(box.State.AutoCollapseDelaySeconds);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启鼠标离开 {delayText} 后自动收起"
            : $"“{box.State.Title}”已关闭自动收起";
    }

    private void FileBoxHoverExpand_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box || box.IsEdgeDocked)
        {
            return;
        }

        var enabled = FileBoxHoverExpandCheckBox.IsChecked == true;
        box.SetHoverExpand(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启鼠标悬停标题栏自动展开"
            : $"“{box.State.Title}”已关闭悬停自动展开";
    }

    private void FileBoxAutoCollapseDelay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (FileBoxAutoCollapseDelayComboBox?.SelectedItem is ComboBoxItem { Tag: string tag }
            && double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            box.SetAutoCollapseDelay(seconds);
            ComponentSettingsStatusText.Text =
                $"“{box.State.Title}”自动收起时间已设为 {FileBoxAutoCollapseRules.FormatShortDelay(seconds)}";
        }
    }

    private void FileBoxIconSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box
            || ReadIconSize(FileBoxIconSizeComboBox) is not { } level)
        {
            return;
        }

        box.SetIconSize(level);
        ComponentSettingsStatusText.Text = $"已保存“{box.State.Title}”的图标大小";
    }

    private void FileBoxCompactTitle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        var enabled = FileBoxCompactTitleCheckBox.IsChecked == true;
        box.SetCompactTitle(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{box.State.Title}”已开启紧凑标题"
            : $"“{box.State.Title}”已关闭紧凑标题";
    }

    private void FileBoxViewMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingViewMode || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        box.SetViewMode(FileBoxListRadio.IsChecked == true ? FileBoxViewMode.List : FileBoxViewMode.Tiles);
        ComponentSettingsStatusText.Text = $"已保存“{box.State.Title}”的显示方式";
    }

    private readonly Dictionary<string, CheckBox> _collectChecks = [];

    private void LoadFileBoxCollect(FileBoxWindow? box)
    {
        if (box is { IsUnclaimedDesktop: true })
        {
            FileBoxCollectPanel.Visibility = Visibility.Collapsed;
            FileBoxDesktopHintPanel.Visibility = Visibility.Collapsed;
            return;
        }
        FileBoxCollectPanel.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        FileBoxDesktopHintPanel.Visibility = box is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshFileBoxCleanDesktopHint();
        if (box is null)
        {
            return;
        }

        if (_collectChecks.Count == 0)
        {
            foreach (var type in FileMappingService.CollectTypes)
            {
                var check = new CheckBox
                {
                    Content = type.Name,
                    Tag = type.Key,
                    Margin = new Thickness(0, 4, 18, 4),
                    ToolTip = string.Join(" ", type.Extensions)
                };
                check.Click += FileBoxCollect_Changed;
                _collectChecks.Add(type.Key, check);
                var panel = FileMappingService.DocumentTypes.Contains(type) ? FileBoxDocumentTypes : FileBoxCollectTypes;
                panel.Children.Add(check);
            }
        }
        RefreshCollectChecks(box.State);
    }

    private void RefreshCollectChecks(FileBoxState state)
    {
        _loadingCollect = true;
        try
        {
            FileBoxCollectFolders.IsChecked = state.CollectFolders;
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in FileMappingService.CollectTypes)
            {
                var check = _collectChecks[type.Key];
                check.IsChecked = type.Extensions.All(state.CollectExtensions.Contains);
                if (check.IsChecked == true)
                {
                    known.UnionWith(type.Extensions);
                }
            }
            FileBoxAllDocuments.IsChecked = FileMappingService.DocumentTypes.All(type => _collectChecks[type.Key].IsChecked == true);
            FileBoxExtraExtensionsEditor.Text = string.Join(
                " ",
                state.CollectExtensions.Where(extension => !known.Contains(extension)));
        }
        finally
        {
            _loadingCollect = false;
        }
    }

    private void FileBoxCollect_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingCollect || _selectedComponentEntry?.Window is not FileBoxWindow box)
        {
            return;
        }

        if (sender == FileBoxAllDocuments)
        {
            foreach (var type in FileMappingService.DocumentTypes)
            {
                _collectChecks[type.Key].IsChecked = FileBoxAllDocuments.IsChecked;
            }
        }

        var extensions = FileMappingService.CollectTypes
            .Where(type => _collectChecks[type.Key].IsChecked == true)
            .SelectMany(type => type.Extensions)
            .Append(FileBoxExtraExtensionsEditor.Text);
        box.SetCollectRule(extensions, FileBoxCollectFolders.IsChecked == true);
        RefreshCollectChecks(box.State);
        ComponentSettingsStatusText.Text = $"已保存“{box.State.Title}”的收纳类型";
    }
}

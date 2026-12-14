using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class LauncherPanelWindow
{
    private bool _editingCategory;
    private LauncherCategory? _categoryToEdit;
    private LauncherCategory? _categoryToRemove;
    private bool _restoreCategories;
    private (Point Start, LauncherCategory Source)? _pendingCategoryDrag;
    private LauncherCategory? _draggedCategory;

    internal Action? CategoriesChanged { get; init; }

    internal void RefreshCategories()
    {
        if (!_closed && !_dismissing) Render(_unfilteredRows, preserveSelection: true);
    }

    private void SaveCategoryChanges()
    {
        _saveOrganizer?.Invoke();
        CategoriesChanged?.Invoke();
    }

    internal static MenuItem CategoryMenuItem(LauncherCategory category, bool isChecked = false)
    {
        // WPF interprets a single underscore in a menu header as an access key.
        var item = new MenuItem { Header = category.Name.Replace("_", "__"), IsChecked = isChecked };
        AutomationProperties.SetName(item, category.Name);
        return item;
    }

    private void OnManageCategoriesClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _dismissing || _saveOrganizer is null || _readCategoryOverrides is null) return;
        var menu = new ContextMenu();
        var create = new MenuItem { Header = "新建分类…" };
        create.Click += (_, _) => Dispatcher.BeginInvoke(() => BeginCategoryEdit(null));
        menu.Items.Add(create);
        menu.Items.Add(new Separator());
        var order = CategoryLayout.Active.Where(item => item.CanEdit).ToArray();
        for (var i = 0; i < order.Length; i++)
        {
            var item = CategoryMenuItem(order[i]);
            AddCategoryCommands(item, order, i);
            menu.Items.Add(item);
        }
        var restore = new MenuItem { Header = "恢复默认分类…" };
        restore.Click += (_, _) => Dispatcher.BeginInvoke(() => BeginCategoryConfirmation(null));
        if (order.Length > 0) menu.Items.Add(new Separator());
        menu.Items.Add(restore);
        ShowNavigationMenu(menu, ManageCategoriesButton);
    }

    private LauncherCategory? CategoryAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(PurposeList, element)
            is FrameworkElement { DataContext: CategoryChip { Purpose: { CanEdit: true } category } }
            ? category : null;

    private void OnPurposeRightClick(object sender, MouseButtonEventArgs args)
    {
        if (ShowCategoryMenu(args.OriginalSource)) args.Handled = true;
    }

    private bool ShowCategoryMenu(object source)
    {
        if (ManageCategoriesButton.Visibility != Visibility.Visible || CategoryAt(source) is not { } category)
            return false;
        var order = PurposeList.Items.OfType<CategoryChip>().Select(chip => chip.Purpose)
            .OfType<LauncherCategory>().Where(item => item.CanEdit).ToList();
        var index = order.IndexOf(category);
        if (index < 0) return false;
        var menu = new ContextMenu();
        AddCategoryCommands(menu, order, index);
        ShowNavigationMenu(menu, source as UIElement ?? PurposeList);
        return true;
    }

    private void AddCategoryCommands(ItemsControl menu, IReadOnlyList<LauncherCategory> order, int index)
    {
        var category = order[index];
        var rename = new MenuItem { Header = "重命名分类" };
        rename.Click += (_, _) => Dispatcher.BeginInvoke(() => BeginCategoryEdit(category));
        menu.Items.Add(rename);
        foreach (var (label, position) in new[] { ("上移", index - 1), ("下移", index + 1) })
        {
            var move = new MenuItem { Header = label, IsEnabled = position >= 0 && position < order.Count };
            if (move.IsEnabled)
            {
                var destination = order[position];
                move.Click += (_, _) => MoveCategory(category, destination);
            }
            menu.Items.Add(move);
        }
        var remove = new MenuItem { Header = "删除分类…" };
        remove.Click += (_, _) => Dispatcher.BeginInvoke(() => BeginCategoryConfirmation(category));
        menu.Items.Add(remove);
    }

    private void BeginCategoryEdit(LauncherCategory? category)
    {
        if (_closed || _dismissing) return;
        BeginGroupEditing(null);
        _editingCategory = true;
        _categoryToEdit = category;
        AutomationProperties.SetName(GroupNameEditor, "分类名称");
        GroupNameEditor.Text = category?.Name ?? "";
        GroupNameEditor.SelectAll();
        SaveGroupButton.Content = category is null ? "创建分类" : "保存";
    }

    private void SaveCategoryEdit()
    {
        var current = _categoryToEdit;
        var saved = CategoryLayout.SaveName(current, GroupNameEditor.Text);
        if (saved is null)
        {
            SetStatusText("请输入 1–32 个字符，避开已有分类和系统保留名称");
            GroupNameEditor.Focus();
            return;
        }
        EndGroupEditing();
        SaveCategoryChanges();
        if (current is null || current == _purpose)
            SelectBrowse(PanelFilter.Apps, saved);
        else
            RefreshCategories();
        SetStatusText(current is null ? "右键应用，选择“更改类别”即可归入新分类" : $"已重命名为「{saved.Name}」");
    }

    private void BeginCategoryConfirmation(LauncherCategory? category)
    {
        if (_closed || _dismissing) return;
        EndGroupEditing(focusSearch: false);
        CancelGroupDelete(focusSearch: false);
        _categoryToRemove = category;
        _restoreCategories = category is null;
        GroupDeletePrompt.Text = category is null
            ? "恢复默认分类的名称和顺序，并重新显示已删除的默认分类？自建分类和手动归类会保留。"
            : category.BuiltIn == LauncherAppCategory.SystemTools && _preferences.HideSystemToolsInOverview
                ? $"删除分类「{category.Name}」？系统工具仍会在总览中隐藏，可通过搜索打开。"
                : $"删除分类「{category.Name}」？其中的应用将归入「其他应用」，仍可搜索。";
        ConfirmDeleteGroupButton.Content = category is null ? "确认恢复" : "确认删除";
        GroupDeleteConfirm.Visibility = Visibility.Visible;
        CancelDeleteGroupButton.Focus();
    }

    private void ConfirmCategoryChange()
    {
        if (_readCategoryOverrides is null || _saveOrganizer is null) return;
        var restore = _restoreCategories;
        var removed = _categoryToRemove;
        CancelGroupDelete();
        if (restore) CategoryLayout.RestoreDefaults();
        else if (removed is null || !CategoryLayout.Remove(removed, _readCategoryOverrides())) return;
        if (removed is not null && _preferences.Resident.SelectedGroup == removed.Key)
            _preferences.Resident.SelectedGroup = null;
        _purpose = CategoryLayout.Active.FirstOrDefault(item => item.Key == _purpose?.Key);
        SaveCategoryChanges();
        RefreshCategories();
        SetStatusText(restore ? "已恢复默认分类" : "已删除分类");
    }

    private void MoveCategory(LauncherCategory source, LauncherCategory destination)
    {
        if (!CategoryLayout.Move(source, destination)) return;
        SaveCategoryChanges();
        RefreshCategories();
    }

    private void OnPurposePointerDown(object sender, MouseButtonEventArgs args)
    {
        _pendingCategoryDrag = ManageCategoriesButton.Visibility == Visibility.Visible
            && CategoryAt(args.OriginalSource) is { } item ? (args.GetPosition(PurposeList), item) : null;
    }

    private void OnPurposePointerEnd(object sender, MouseEventArgs args) => _pendingCategoryDrag = null;

    private void OnPurposePointerMove(object sender, MouseEventArgs args)
    {
        if (args.LeftButton != MouseButtonState.Pressed) _pendingCategoryDrag = null;
        if (_pendingCategoryDrag is not { } pending) return;
        var delta = args.GetPosition(PurposeList) - pending.Start;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pendingCategoryDrag = null;
        _draggedCategory = pending.Source;
        try
        {
            DragDrop.DoDragDrop(PurposeList, new DataObject("BingLan.LauncherCategory", pending.Source.Key), DragDropEffects.Move);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
        finally { _draggedCategory = null; }
    }

    private void OnPurposeDragOver(object sender, DragEventArgs args)
    {
        args.Effects = _draggedCategory is not null && CategoryAt(args.OriginalSource) is { } target && target != _draggedCategory
            ? DragDropEffects.Move : DragDropEffects.None;
        args.Handled = true;
    }

    private void OnPurposeDrop(object sender, DragEventArgs args)
    {
        if (_draggedCategory is { } source && CategoryAt(args.OriginalSource) is { } target)
            MoveCategory(source, target);
        args.Handled = true;
    }
}

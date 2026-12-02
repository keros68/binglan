using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.App.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Group-roster manager shared by the panel and the desktop card:
/// create, rename and delete groups. All operations go through the
/// service (which keeps the roster and the entries in step and
/// raises the change events both faces refresh from); deleting a
/// group only unassigns its entries, it never deletes an entry.
/// </summary>
public partial class ClipboardGroupsWindow : Window
{
    private static readonly SolidColorBrush RowBackgroundBrush = new(Color.FromRgb(0x26, 0x30, 0x3F));

    private readonly ClipboardHistoryService _service;

    internal ClipboardGroupsWindow(ClipboardHistoryService service)
    {
        _service = service;
        InitializeComponent();
        RefreshList();
        _service.GroupsChanged += OnGroupsChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _service.GroupsChanged -= OnGroupsChanged;
        base.OnClosed(e);
    }

    private void OnGroupsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshList);
            return;
        }
        RefreshList();
    }

    private void RefreshList()
    {
        GroupHost.Children.Clear();
        var groups = _service.Groups;
        EmptyText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var group in groups)
        {
            GroupHost.Children.Add(BuildRow(group));
        }
    }

    private Border BuildRow(string group)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock
        {
            Text = group,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(name, 0);
        grid.Children.Add(name);

        var rename = new Button
        {
            Content = "改名",
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(8, 0, 0, 0),
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF))
        };
        rename.Click += (_, _) =>
        {
            var next = ClipboardTextInputWindow.Prompt(
                this,
                "重命名分组",
                group,
                value => value.Length == 0 ? "分组名不能为空。" : null);
            if (next is null)
            {
                return;
            }
            ShowStatus(_service.RenameGroup(group, next)
                ? null
                : "改名失败：分组不存在，或新名称已被其他分组占用。");
            RefreshList();
        };
        Grid.SetColumn(rename, 1);
        grid.Children.Add(rename);

        var delete = new Button
        {
            Content = "删除",
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(6, 0, 0, 0),
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF))
        };
        delete.Click += (_, _) =>
        {
            _service.DeleteGroup(group);
            RefreshList();
        };
        Grid.SetColumn(delete, 2);
        grid.Children.Add(delete);

        return new Border
        {
            Background = RowBackgroundBrush,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid
        };
    }

    private void NewGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var name = ClipboardTextInputWindow.Prompt(
            this,
            "新建分组",
            string.Empty,
            value => value.Length == 0 ? "分组名不能为空。" : null);
        if (name is null)
        {
            return;
        }
        ShowStatus(_service.CreateGroup(name)
            ? null
            : "新建失败：这个分组名已存在。");
        RefreshList();
    }

    private void ShowStatus(string? message)
    {
        StatusText.Text = message ?? string.Empty;
        StatusText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}

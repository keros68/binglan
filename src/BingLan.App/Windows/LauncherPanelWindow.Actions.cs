using System.Windows;
using System.Windows.Controls;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public partial class LauncherPanelWindow
{
    internal Func<LauncherQuickAction, string?>? ExecuteQuickAction { get; init; }
    internal Func<IReadOnlyList<(Guid Id, string Title)>>? ReadTodoTargets { get; init; }
    internal Func<Guid, string, string, string?>? CreateLinkedTodo { get; init; }

    private bool UpdateQuickAction()
    {
        if (QuickActionButton is null) return false;
        var action = !_composing && _filter == PanelFilter.All && ExecuteQuickAction is not null
            ? LauncherActionRules.Parse(SearchBox.Text) : null;
        var wasVisible = QuickActionButton.Visibility == Visibility.Visible;
        if (!wasVisible && action is null) return false;
        QuickActionButton.Content = action switch
        {
            null => null,
            { Kind: LauncherActionKind.Countdown } => UiText.Format("LauncherTimer", action.Seconds / 60),
            { Query.Length: 0 } => UiText.Get("LauncherSettings"),
            _ => UiText.Format("LauncherFindSettings", action.Query)
        };
        var visible = action is not null;
        if (visible != wasVisible)
        {
            QuickActionButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            BrowsingArea.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            UpdateFilters();
            // Keep the text caret in place while the rows underneath disappear or return.
            ApplyPanelHeight(keepTop: true);
        }
        if (visible)
        {
            _rows = [];
            _unfilteredRows = [];
            ResultsList.ItemsSource = null;
            EmptyHint.Visibility = SearchScope.Visibility = SourceFilter.Visibility = Visibility.Collapsed;
            SetStatusText(UiText.Get("LauncherCommand"));
        }
        return visible;
    }

    private void OnQuickActionClick(object sender, RoutedEventArgs args) => RunQuickAction();

    private void RunQuickAction()
    {
        if (_closed || _dismissing || _composing || !QuickActionButton.IsVisible || ExecuteQuickAction is null
            || LauncherActionRules.Parse(SearchBox.Text) is not { } action) return;
        var error = ExecuteQuickAction(action);
        if (error is not null)
        {
            SetStatusText(error);
            return;
        }
        // Show-desktop mode restores minimized windows on cancellation only.
        LaunchedTarget = true;
        ClosePanel(restoreForeground: false);
    }

    private void AddLinkedTodoMenu(ContextMenu menu, PanelRow row, string path)
    {
        if (CreateLinkedTodo is null || ReadTodoTargets is null
            || row.Entry.Candidate.Kind == TopBarSearchItemKind.App) return;
        var add = new MenuItem { Header = UiText.Get("LinkedTodo") };
        foreach (var target in ReadTodoTargets())
        {
            var item = new MenuItem { Header = target.Title };
            item.Click += async (_, _) => await AddLinkedTodoAsync(target.Id, row.Name, path);
            add.Items.Add(item);
        }
        if (add.Items.Count > 0) add.Items.Add(new Separator());
        var create = new MenuItem { Header = UiText.Get("LinkedTodoCard") };
        create.Click += async (_, _) => await AddLinkedTodoAsync(Guid.Empty, row.Name, path);
        add.Items.Add(create);
        menu.Items.Add(add);
    }

    private async Task AddLinkedTodoAsync(Guid target, string title, string path)
    {
        if (!await CheckLocalTargetAsync(path) || _closed || _dismissing) return;
        var result = CreateLinkedTodo?.Invoke(target, title, path);
        if (result is not null) SetStatusText(result);
    }
}

using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private string? ExecuteLauncherAction(LauncherQuickAction action)
    {
        if (_isExiting || _exitRequested) return UiText.Get("LauncherClosing");
        if (action.Kind == LauncherActionKind.Settings)
        {
            OpenSettings();
            _settingsWindow?.OpenLauncherSearch(action.Query);
            return null;
        }
        if (!CanPresentRootWidgets || _desktopHidden || _sessionLocked || IsGameModeActive) return UiText.Get("LauncherUnavailable");
        var focus = _state.FocusAssistant;
        if (action.Kind != LauncherActionKind.Countdown || _windows.OfType<FocusWidgetWindow>().Any(window => window.IsInlineEditing)
            || !LauncherActionRules.TryStartCountdown(focus, action.Seconds, DateTimeOffset.Now))
            return UiText.Get(focus.CountdownLoop || !string.IsNullOrWhiteSpace(focus.CountdownTaskName)
                ? "LauncherNamedTimer" : "LauncherBusy");
        _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = true;
        ApplyFocusAssistantCard();
        ScheduleSave();
        return null;
    }

    private IEnumerable<TodoWidgetState> LauncherTodos() =>
        _windows.OfType<TodoWidgetWindow>().Where(window => !window.IsClosingOrClosed)
            .Select(window => window.State).Concat(_state.TodoWidgets).DistinctBy(state => state.Id);

    private IReadOnlyList<(Guid Id, string Title)> ReadLauncherTodoTargets() =>
        WidgetTitleRules.DestinationLabels(LauncherTodos().Select(state => (state.Id, state.Title)));

    private string? CreateLauncherLinkedTodo(Guid id, string title, string path)
    {
        if (_isExiting || _exitRequested) return UiText.Get("LauncherClosing");
        TodoWidgetState? state;
        if (id == Guid.Empty)
        {
            var before = LauncherTodos().Select(target => target.Id).ToHashSet();
            AddTodo();
            state = LauncherTodos().FirstOrDefault(todo => !before.Contains(todo.Id));
        }
        else state = LauncherTodos().FirstOrDefault(todo => todo.Id == id);
        if (state is null) return UiText.Get("LinkedTodoMissing");
        AddTodayTodo(state, title, path);
        return UiText.Format("LinkedTodoAdded", state.Title);
    }
}

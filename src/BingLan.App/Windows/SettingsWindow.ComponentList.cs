using System.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void RefreshComponentList(
        WidgetWindowBase? preferredWindow = null,
        DesktopComponentKind? preferredKind = null)
    {
        if (DesktopComponentList is null)
        {
            return;
        }

        var windows = GetActiveScreenWindows();
        SyncObservedWidgetTitles(windows);
        var entries = new List<DesktopComponentSettingsEntry>();
        foreach (var kind in CurrentComponentKinds)
        {
            var matchingWindows = windows
                .Where(window =>
                    TryGetDesktopComponentKind(window, out var windowKind) &&
                    windowKind == kind)
                .ToArray();
            if (matchingWindows.Length == 0)
            {
                entries.Add(CreateComponentEntry(kind, null));
                continue;
            }

            entries.AddRange(matchingWindows.Select(window => CreateComponentEntry(kind, window)));
        }
        entries.AddRange(windows
            .Where(window => !TryGetDesktopComponentKind(window, out _))
            .Select(CreateWidgetEntry));
        if (!_widgetProvider().OfType<FileBoxWindow>().Any(box => box.IsUnclaimedDesktop))
        {
            entries.Add(new DesktopComponentSettingsEntry(
                UnclaimedDesktopRules.Title,
                "未归类文件",
                _maintenance.ReadUnclaimedDesktopStatus().Short,
                null,
                null)
            {
                IsUnclaimedPlaceholder = true
            });
        }

        var previousWasUnclaimed = _selectedComponentEntry?.IsUnclaimedDesktop == true;
        DesktopComponentList.ItemsSource = entries;
        if (entries.Any(entry => entry.Window is FileBoxWindow))
        {
            ClearQuickActionFallbackStatus();
        }
        var selected = preferredWindow is not null
            ? entries.FirstOrDefault(entry => ReferenceEquals(entry.Window, preferredWindow))
            : null;
        // The unclaimed box comes and goes as a window; the selection stays on it.
        selected ??= previousWasUnclaimed && preferredKind is null
            ? entries.FirstOrDefault(entry => entry.IsUnclaimedDesktop)
            : null;
        selected ??= preferredKind is { } requestedKind
            ? entries.FirstOrDefault(entry => entry.Kind == requestedKind)
            : null;
        selected ??= entries.FirstOrDefault();
        DesktopComponentList.SelectedItem = selected;
        if (selected is not null)
        {
            ScrollSelectedComponentIntoView(selected);
        }
        else
        {
            UpdateMoveScreenControls(null);
        }
        ScheduleComponentListOverflowUpdate();
        if (ModulesHubPage?.Visibility == Visibility.Visible)
        {
            RefreshModulesHub();
        }
    }

    private DesktopComponentSettingsEntry CreateComponentEntry(
        DesktopComponentKind kind,
        WidgetWindowBase? window)
    {
        var component = ActiveDesktopExperience.GetComponent(kind);
        var locked = window?.IsWidgetLocked ?? component.IsLocked;
        return new DesktopComponentSettingsEntry(
            window is null ? DesktopExperienceRules.GetComponentName(kind) : GetWidgetName(window),
            kind == DesktopComponentKind.Todo ? "待办卡片" : "桌面信息",
            !IsComponentShown(kind) ? "未显示" : locked ? "已锁定" : "可拖动",
            kind,
            window);
    }

    private static DesktopComponentSettingsEntry CreateWidgetEntry(WidgetWindowBase window)
    {
        var typeName = window switch
        {
            NoteWidgetWindow => "普通便签",
            FileBoxWindow { IsGrouped: true } => "分组收纳盒",
            FileBoxWindow => "文件收纳盒",
            _ => "桌面卡片"
        };
        return new DesktopComponentSettingsEntry(
            GetWidgetListDisplayName(window),
            typeName,
            !IsWidgetShown(window) ? "未显示" : window.IsWidgetLocked ? "已锁定" : "可拖动",
            null,
            window);
    }

    private static bool TryGetDesktopComponentKind(
        WidgetWindowBase window,
        out DesktopComponentKind kind)
    {
        switch (window)
        {
            case TodoWidgetWindow:
                kind = DesktopComponentKind.Todo;
                return true;
            case InformationWidgetWindow { ComponentKind: { } componentKind }:
                kind = componentKind;
                return true;
            case QuickPlacesWindow places:
                kind = places.ComponentKind;
                return true;
            case PeripheralBatteryWidgetWindow batteryWindow:
                kind = batteryWindow.ComponentKind;
                return true;
            case FocusWidgetWindow focus:
                kind = focus.ComponentKind;
                return true;
            case ResidentLauncherWindow resident:
                kind = resident.ComponentKind;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static string GetWidgetName(WidgetWindowBase window) => window switch
    {
        TodoWidgetWindow todo => todo.State.Title,
        NoteWidgetWindow note => note.State.Title,
        FileBoxWindow box => box.State.Title,
        InformationWidgetWindow { ComponentKind: { } kind } =>
            DesktopExperienceRules.GetComponentName(kind),
        _ => window.Title
    };

    private static string GetWidgetListDisplayName(WidgetWindowBase window) => window switch
    {
        FileBoxWindow box => FileBoxGroupRules.FormatGroupDisplayTitle(box.Tabs, box.State.Id),
        _ => GetWidgetName(window)
    };
}

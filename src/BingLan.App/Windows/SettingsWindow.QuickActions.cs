using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private const string DefaultComponentStatusText = "修改后立即生效";
    private string? _activeQuickActionFallbackStatus;

    private void InitializeQuickActions()
    {
        // Homepage quick actions were replaced by the Lume-style Modules Hub and compact status pills.
    }

    private void QuickActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }
            && !ExecuteQuickAction(key, focus: true))
        {
            ShowQuickActionUnavailableStatus();
        }
    }

    internal bool ExecuteQuickAction(string key, bool focus = true)
    {
        var action = SettingsQuickActions.FindByKey(key);
        if (action is null)
        {
            ClearQuickActionFallbackStatus();
            ShowQuickActionUnavailableStatus();
            return false;
        }

        return ExecuteQuickAction(action, focus);
    }

    internal bool ExecuteQuickAction(SettingsQuickAction action, bool focus = true)
    {
        ClearQuickActionFallbackStatus();

        if (string.Equals(action.Key, SettingsQuickActions.OrganizeDesktopFilesKey, StringComparison.Ordinal)
            && _activeScreenKey is not null)
        {
            SelectActiveScreen(null);
        }

        var refreshedComponents = false;
        if (string.Equals(action.ExpectedPageKey, SettingsNavigationRules.ComponentsPageKey, StringComparison.Ordinal))
        {
            RefreshComponentList(_selectedComponentEntry?.Window, _selectedComponentEntry?.Kind);
            refreshedComponents = true;
        }

        var primaryTarget = FindName(action.TargetKey) as FrameworkElement;
        var entry = primaryTarget is not null ? FindSearchEntryForTarget(primaryTarget) : null;
        if (!refreshedComponents && entry is not null && ReferenceEquals(entry.Page, ComponentsPage))
        {
            RefreshComponentList(_selectedComponentEntry?.Window, _selectedComponentEntry?.Kind);
            refreshedComponents = true;
        }

        var isPrimarySearchEntryAvailable = entry is not null && IsSearchEntryAvailable(entry);
        var fallbackTarget = !string.IsNullOrWhiteSpace(action.FallbackTargetKey)
            ? FindName(action.FallbackTargetKey) as FrameworkElement
            : null;
        var isPrimaryDomainAvailable = IsQuickActionPrimaryDomainAvailable(action);

        var resolution = SettingsQuickActions.ResolveExecution(
            action,
            hasPrimaryTarget: primaryTarget is not null,
            hasPrimarySearchEntry: entry is not null,
            isPrimarySearchEntryAvailable: isPrimarySearchEntryAvailable,
            hasFallbackTarget: fallbackTarget is not null,
            isPrimaryDomainAvailable: isPrimaryDomainAvailable);

        switch (resolution.Mode)
        {
            case SettingsQuickActionExecutionMode.OpenPrimarySearchEntry:
                ClearQuickActionStatus();
                OpenSearchResult(entry!, focus);
                return true;

            case SettingsQuickActionExecutionMode.JumpToPrimaryTarget:
                ClearQuickActionStatus();
                JumpToTarget(primaryTarget!, focus);
                return true;

            case SettingsQuickActionExecutionMode.JumpToFallbackTarget:
                ClearQuickActionStatus();
                JumpToTarget(fallbackTarget!, focus);
                if (resolution.ShowFallbackStatus
                    && !string.IsNullOrWhiteSpace(action.FallbackStatusMessage)
                    && ComponentSettingsStatusText is not null
                    && FindOwningPage(fallbackTarget!) is { } owner
                    && ReferenceEquals(owner.Page, ComponentsPage))
                {
                    ComponentSettingsStatusText.Text = action.FallbackStatusMessage;
                    _activeQuickActionFallbackStatus = action.FallbackStatusMessage;
                }
                return true;

            default:
                ShowQuickActionUnavailableStatus();
                return false;
        }
    }

    private bool IsQuickActionPrimaryDomainAvailable(SettingsQuickAction action)
    {
        if (string.Equals(action.Key, SettingsQuickActions.OrganizeDesktopFilesKey, StringComparison.Ordinal)
            || string.Equals(action.ExpectedScope, "FileBox", StringComparison.Ordinal))
        {
            return GetActiveScreenWindows().OfType<FileBoxWindow>().Any();
        }

        if (string.Equals(action.ExpectedScope, "Kind:Weather", StringComparison.Ordinal))
        {
            return DesktopComponentList?.Items.OfType<DesktopComponentSettingsEntry>()
                .Any(item => item.Kind == DesktopComponentKind.Weather) == true;
        }

        return true;
    }

    private void ShowQuickActionUnavailableStatus()
    {
    }

    private void ClearQuickActionStatus()
    {
    }

    private void ClearQuickActionFallbackStatus()
    {
        if (_activeQuickActionFallbackStatus is null)
        {
            return;
        }

        if (ComponentSettingsStatusText is not null
            && string.Equals(ComponentSettingsStatusText.Text, _activeQuickActionFallbackStatus, StringComparison.Ordinal))
        {
            ComponentSettingsStatusText.Text = DefaultComponentStatusText;
        }

        _activeQuickActionFallbackStatus = null;
    }

    private void StopQuickActionTimers()
    {
    }
}

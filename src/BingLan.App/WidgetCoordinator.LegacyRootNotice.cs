using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private LegacyRootNoticeWindow? _legacyRootNoticeWindow;
    private TrayMenuItem? _legacyRootNoticeMenuItem;
    private bool _legacyRootNoticeAutoShown;

    internal bool HasOpenLegacyRootNoticeWindow => _legacyRootNoticeWindow is { IsVisible: true };

    internal bool IsLegacyRootNoticeTrayItemVisible => _legacyRootNoticeMenuItem?.Visible == true;

    internal void UpdateLegacyRootNotice(bool allowAutoShow = false)
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        var evaluation = EvaluateLegacyRootNotice(allowAutoShow);
        if (_legacyRootNoticeMenuItem is not null)
        {
            _legacyRootNoticeMenuItem.Visible = evaluation.TrayVisible;
        }

        if (evaluation.CloseWindow)
        {
            CloseLegacyRootNoticeWindow();
            return;
        }

        _legacyRootNoticeWindow?.UpdateCandidate(evaluation.Candidate?.MonitorKey, evaluation.CandidateDescription);
        _legacyRootNoticeAutoShown = evaluation.NextAutoShown;

        if (evaluation.AutoShowWindow)
        {
            ShowLegacyRootNoticeWindow(
                activate: false,
                evaluation.Candidate?.MonitorKey,
                evaluation.CandidateDescription);
        }
    }

    private void OpenLegacyRootNoticeFromTray()
    {
        var evaluation = EvaluateLegacyRootNotice(allowAutoShow: false);
        if (_legacyRootNoticeMenuItem is not null)
        {
            _legacyRootNoticeMenuItem.Visible = evaluation.TrayVisible;
        }

        if (evaluation.CloseWindow)
        {
            CloseLegacyRootNoticeWindow();
            return;
        }

        _legacyRootNoticeAutoShown = true;
        ShowLegacyRootNoticeWindow(
            activate: true,
            evaluation.Candidate?.MonitorKey,
            evaluation.CandidateDescription);
    }

    private void ShowLegacyRootNoticeWindow(bool activate, string? monitorKey, string? description)
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        if (_legacyRootNoticeWindow is not null)
        {
            _legacyRootNoticeWindow.UpdateCandidate(monitorKey, description);
            _legacyRootNoticeWindow.SetStatus(null);
            if (!_legacyRootNoticeWindow.IsVisible)
            {
                _legacyRootNoticeWindow.Show();
            }
            if (activate)
            {
                if (_legacyRootNoticeWindow.WindowState == System.Windows.WindowState.Minimized)
                {
                    _legacyRootNoticeWindow.WindowState = System.Windows.WindowState.Normal;
                }
                _legacyRootNoticeWindow.Activate();
            }
            return;
        }

        var window = new LegacyRootNoticeWindow(new LegacyRootNoticeActions
        {
            BindToScreen = BindLegacyRootFromNotice,
            SwitchToSharedDesktop = SwitchToSharedDesktopFromNotice,
            OpenDisplaySettings = () => OpenSettings(SettingsNavigationRules.DisplaysPageKey)
        });
        window.UpdateCandidate(monitorKey, description);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_legacyRootNoticeWindow, window))
            {
                _legacyRootNoticeWindow = null;
            }
        };
        _legacyRootNoticeWindow = window;
        window.Show();
        if (activate)
        {
            window.Activate();
        }
    }

    private void CloseLegacyRootNoticeWindow()
    {
        if (_legacyRootNoticeWindow is not { } window)
        {
            return;
        }

        _legacyRootNoticeWindow = null;
        window.Close();
    }

    private bool BindLegacyRootFromNotice(string monitorKey)
    {
        if (BindLegacyRootToScreen(monitorKey))
        {
            _settingsWindow?.SelectActiveScreen(null);
            CloseLegacyRootNoticeWindow();
            return true;
        }

        SyncMultiScreenRuntime();
        UpdateLegacyRootNotice(allowAutoShow: false);
        return false;
    }

    private void SwitchToSharedDesktopFromNotice()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.SetMultiScreenEnabledFromUi(false);
        }
        else
        {
            SetMultiScreenEnabled(false);
        }

        CloseLegacyRootNoticeWindow();
    }

    private LegacyRootNoticeEvaluation EvaluateLegacyRootNotice(bool allowAutoShow)
    {
        if (!LegacyRootNoticeRules.ShouldNotify(_state))
        {
            return LegacyRootNoticeRules.Evaluate(_state, [], allowAutoShow, _legacyRootNoticeAutoShown);
        }

        var monitors = MonitorIdentityResolver.ResolveConnected();
        var candidates = monitors
            .Select(m => new RootBindingCandidate(
                m.MonitorKey,
                m.IsPrimary,
                m.IsPersistentIdentity,
                m.DisplayLabel,
                m.DisplayIndex))
            .ToArray();
        return LegacyRootNoticeRules.Evaluate(_state, candidates, allowAutoShow, _legacyRootNoticeAutoShown);
    }
}

using System.Windows;
using System.Windows.Media;
using BingLan.App.Dock;
using BingLan.Core.Dock;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private void Report(WindowCommandResult result) => ReportWithAnchor(result, anchor: null);

    private bool CloseWindowFromPreview(TrackedWindow window, UIElement? anchor)
    {
        if (!IsOnDockMonitor(window.Handle))
        {
            _windowPreview.Close();
            RefreshWindows();
            return false;
        }
        var result = WindowCommandService.CloseSingle(window);
        if (!result.Succeeded)
        {
            _windowPreview.Close();
            ReportWithAnchor(result, anchor);
            return false;
        }
        return true;
    }

    private void ReportWithAnchor(WindowCommandResult result, UIElement? anchor)
    {
        if (!result.Succeeded)
        {
            CheckUninstalledPinsAfterFailedLaunch();
        }
        else
        {
            _lastLaunchedPinKey = null;
        }
        if (!result.Succeeded && !string.IsNullOrWhiteSpace(result.Message))
        {
            var offerElevatedButton = result.OfferEnableElevatedControl
                && ElevatedHelper is not null
                && !Environment.IsPrivilegedProcess
                && result.BlockedWindowHandle != 0
                && result.BlockedOperation != ElevatedWindowOperation.None;
            var offerTaskbarButton = result.OfferTaskbarReveal
                && CanRevealHiddenTaskbar?.Invoke() == true
                && TryRevealHiddenTaskbarAsync is not null;

            string? primaryLabel = null;
            Action? primaryAction = null;
            string? secondaryLabel = null;
            Action? secondaryAction = null;

            if (offerElevatedButton)
            {
                primaryLabel = ElevatedWindowControlRules.ActionButtonLabel(_state.AllowElevatedWindowControl);
                primaryAction = () => _ = EnableAndRetryElevatedControlAsync(result, anchor);
                if (offerTaskbarButton)
                {
                    secondaryLabel = "临时显示原生任务栏";
                    secondaryAction = () => _ = RevealHiddenTaskbarFromHintAsync();
                }
            }
            else if (offerTaskbarButton)
            {
                primaryLabel = "临时显示原生任务栏";
                primaryAction = () => _ = RevealHiddenTaskbarFromHintAsync();
            }

            LastCommandFailureShownInline = ShowActionHint(
                result.Message,
                anchor,
                primaryLabel,
                primaryAction,
                secondaryLabel,
                secondaryAction);
            try
            {
                CommandFailed?.Invoke(result.Message);
            }
            finally
            {
                LastCommandFailureShownInline = false;
            }
        }
    }

    private void ReportCommandResult(WindowCommandResult result) => ReportCommandResultWithAnchor(result, anchor: null);

    private void ReportCommandResultWithAnchor(WindowCommandResult result, UIElement? anchor,
        IReadOnlySet<uint>? attentionPids = null)
    {
        if (!result.Succeeded && result.OpenTrayRecommended)
        {
            var monitorHandle = _appBar?.Monitor?.MonitorHandle ?? 0;
            var targets = result.DirectTrayProcessIds ?? attentionPids;
            var opened = targets is { Count: > 0 } && TryOpenTrayWithAttention is { } openForAccount
                ? openForAccount(monitorHandle, targets)
                : TryOpenTrayForApplication?.Invoke(monitorHandle) == true;
            if (opened) return;
            // The Dock can host its own panel even when the top bar is disabled.
            if (!TopBarWindow.LeftClickOpensTrayPanel)
            {
                result = result with { OfferTaskbarReveal = true };
            }
            else if (anchor is System.Windows.Controls.Button { IsLoaded: true } button
                && ControlCenterServices is { } services && _appBar?.Monitor is not null)
            {
                OpenTraySurface(button, services);
                if (_trayPanel is { IsVisible: true }) return;
            }
        }
        ReportWithAnchor(result, anchor);
    }

    private async Task RevealHiddenTaskbarFromHintAsync()
    {
        if (_closing || TryRevealHiddenTaskbarAsync is null)
        {
            return;
        }
        var monitorHandle = _appBar?.Monitor?.MonitorHandle ?? 0;
        if (!await TryRevealHiddenTaskbarAsync(monitorHandle))
        {
            LastCommandFailureShownInline = false;
            CommandFailed?.Invoke("未能临时显示原生任务栏，请按 Alt+Tab 切换窗口。");
        }
    }

    private async Task EnableAndRetryElevatedControlAsync(WindowCommandResult blocked, UIElement? anchor)
    {
        if (_closing || ElevatedHelper is null)
        {
            return;
        }

        var (retryResult, authorized) = await WindowCommandService.RetryBlockedWithElevatedHelperAsync(
            ElevatedHelper,
            blocked.BlockedWindowHandle,
            blocked.BlockedWindowProcessId,
            blocked.BlockedDisplayName,
            blocked.BlockedOperation,
            _toggleCooldown);
        if (_closing)
        {
            return;
        }

        if (authorized && !_state.AllowElevatedWindowControl)
        {
            _state.AllowElevatedWindowControl = true;
            DockStateChanged?.Invoke();
        }

        if (retryResult.Succeeded)
        {
            RefreshWindows();
            return;
        }

        if (retryResult.NoLiveWindows)
        {
            RefreshWindows();
            return;
        }

        // If the user explicitly cancelled UAC, keep quiet rather than popping the same hint again immediately.
        if (ElevatedHelper.UacDeclinedThisSession && retryResult.OfferEnableElevatedControl)
        {
            return;
        }

        ReportWithAnchor(retryResult, anchor);
    }

    private bool ShowActionHint(
        string message,
        UIElement? anchor,
        string? actionLabel = null,
        Action? action = null,
        string? secondaryActionLabel = null,
        Action? secondaryAction = null)
    {
        if (_closing || !IsVisible)
        {
            return false;
        }

        CloseActionHint();
        var placementTarget = anchor is FrameworkElement { IsLoaded: true } loadedAnchor
            ? loadedAnchor
            : (UIElement)DockSurface;
        var darkSurface = IsDarkDockSurface();
        var hint = new NonActivatingHintPopup(
            placementTarget,
            InwardMenuPlacement(CurrentEdge),
            darkSurface,
            message,
            actionLabel,
            action,
            secondaryActionLabel: secondaryActionLabel,
            secondaryAction: secondaryAction);
        hint.Opened += (_, _) =>
        {
            _hintOpen = true;
            _openHint = hint;
        };
        hint.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openHint, hint))
            {
                _hintOpen = false;
                _openHint = null;
            }
        };
        hint.Open();
        return true;
    }

    private void CloseActionHint()
    {
        if (_openHint is { } hint)
        {
            hint.Close();
            _openHint = null;
            _hintOpen = false;
        }
    }

    private bool IsDarkDockSurface() =>
        _lastAdaptiveDarkInk is { } adaptiveDarkInk
            ? !adaptiveDarkInk
            : TryFindResource("DockSurfaceBrush") is SolidColorBrush brush
                && (0.2126d * brush.Color.R + 0.7152d * brush.Color.G + 0.0722d * brush.Color.B) / 255d <= 0.6d;
}

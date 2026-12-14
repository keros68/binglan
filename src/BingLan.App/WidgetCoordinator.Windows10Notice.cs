using BingLan.App.Windows;
using BingLan.Core.Models;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private Windows10NoticeWindow? _windows10NoticeWindow;

    internal Windows10NoticeWindow? OpenWindows10NoticeWindow => _windows10NoticeWindow;

    internal void ShowWindows10NoticeIfNeeded(int windowsBuild)
    {
        // The unbound-cards notice opens in the same place and needs an answer, so it goes first.
        if (_isExiting || _exitRequested || _windows10NoticeWindow is not null
            || HasOpenLegacyRootNoticeWindow
            || !Windows10NoticeRules.ShouldShow(_state, windowsBuild))
        {
            return;
        }

        var window = new Windows10NoticeWindow();
        window.Closed += (_, _) =>
        {
            // Closed by the app itself (exit or sign-out): the user has not answered yet.
            if (!ReferenceEquals(_windows10NoticeWindow, window))
            {
                return;
            }
            _windows10NoticeWindow = null;
            if (_isExiting || _exitRequested || _sessionEndingPending)
            {
                return;
            }
            _state.Windows10NoticeAcknowledged = true;
            ScheduleSave();
        };
        _windows10NoticeWindow = window;
        window.Show();
    }

    private void CloseWindows10NoticeWindow()
    {
        var window = _windows10NoticeWindow;
        _windows10NoticeWindow = null;
        window?.Close();
    }
}

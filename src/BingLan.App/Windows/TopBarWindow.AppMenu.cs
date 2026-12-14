using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.Core.Models;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;

namespace BingLan.App.Windows;

/// <summary>
/// The BingLan menu button opens a short menu with
/// the settings, the overview card and exit, so a new user finds the settings without
/// knowing about the tray icon or the bar's right-click menu.
/// </summary>
public partial class TopBarWindow
{
    private const double AppMenuIconSize = 16d;
    private static ImageSource? s_appMenuIcon;

    private void AddAppMenuButton(StackPanel panel)
    {
        var icon = new Image
        {
            Source = AppMenuIcon(),
            Width = AppMenuIconSize,
            Height = AppMenuIconSize,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);

        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Content = icon,
            Focusable = true
        };
        AutomationProperties.SetName(button, "冰蓝桌面菜单");
        SetModuleGlassToolTip(button, "冰蓝桌面：设置与更多");
        button.Click += (_, _) => Dispatcher.BeginInvoke(() => OpenAppMenu(button), DispatcherPriority.Input);
        _modules[TopBarModuleKind.AppMenu] = button;
        panel.Children.Add(button);
    }

    private void OpenAppMenu(Button anchor)
    {
        if (_closing || !IsVisible)
        {
            return;
        }

        if (_barMenu is { IsOpen: true } existing)
        {
            existing.IsOpen = false;
        }
        CloseFlyoutsBeforeOpening();
        CloseTrayPanel();
        var popupPalette = ResolveTopBarPopupPalette();
        var menu = new NonActivatingPopupMenu(
            anchor,
            _state.ShowAtBottom ? PlacementMode.Top : PlacementMode.Bottom,
            darkSurface: !popupPalette.UseDarkInk,
            palette: popupPalette);
        menu.AddItem("打开冰蓝设置…", _environment.OpenAppSettings);
        if (_environment.IsLauncherEnabled)
        {
            menu.AddItem("打开冰蓝总览卡", _environment.ToggleLauncherPanel);
        }
        menu.AddItem("顶栏设置…", () => _environment.OpenTopBarSettings());
        menu.AddItem("菜单按钮位置与显示…", _environment.OpenAppMenuSettings);
        menu.AddSeparator();
        menu.AddItem("退出冰蓝桌面", _environment.ExitApp);
        menu.Opened += (_, _) =>
        {
            _menuOpen = true;
            _barMenu = menu;
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_barMenu, menu))
            {
                _menuOpen = false;
                _barMenu = null;
            }
        };
        menu.IsOpen = true;
    }

    /// <summary>The app icon's frame nearest 32 px, so it stays sharp at 200% scaling.</summary>
    private static ImageSource AppMenuIcon()
    {
        if (s_appMenuIcon is { } cached)
        {
            return cached;
        }

        var decoder = BitmapDecoder.Create(
            new Uri("pack://application:,,,/BingLan;component/Assets/Brand/BingLan.ico", UriKind.Absolute),
            BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);
        var frame = decoder.Frames
            .OrderBy(candidate => candidate.PixelWidth >= 32 ? candidate.PixelWidth : int.MaxValue - candidate.PixelWidth)
            .First();
        frame.Freeze();
        s_appMenuIcon = frame;
        return frame;
    }
}

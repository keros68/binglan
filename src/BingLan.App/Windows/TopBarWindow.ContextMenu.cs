using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.Core.Models;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    private void BuildContextMenu()
    {
        var menu = new ContextMenu();
        var search = new MenuItem { Header = "搜索应用、文件…" };
        search.Click += (_, _) => Dispatcher.BeginInvoke(TriggerSearch, DispatcherPriority.Input);
        if (IsSearchEntryEnabled) menu.Items.Add(search);
        var settings = new MenuItem { Header = "在冰蓝桌面中设置…" };
        settings.Click += (_, _) => _environment.OpenTopBarSettings();
        var exit = new MenuItem { Header = "退出冰蓝桌面" };
        exit.Click += (_, _) => _environment.ExitApp();
        menu.Items.Add(settings);
        menu.Items.Add(exit);
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        ContextMenu = menu;

        ContextMenuOpening += (_, args) => args.Handled = true;
        Surface.MouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            var hitModule = HitTestModule(args.OriginalSource as DependencyObject);
            Dispatcher.BeginInvoke(() => OpenBarContextMenu(hitModule), DispatcherPriority.Input);
        };
    }

    private TopBarModuleKind? HitTestModule(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, _activity?.Button)) return TopBarModuleKind.Clock;
            if (ReferenceEquals(current, _attentionPanel))
            {
                return TopBarModuleKind.Attention;
            }
            foreach (var (kind, element) in _modules)
            {
                if (ReferenceEquals(current, element))
                {
                    return kind;
                }
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void OpenBarContextMenu(TopBarModuleKind? hitModule = null)
    {
        if (_closing || !IsVisible)
        {
            return;
        }

        if (_barMenu is { IsOpen: true } existing)
        {
            existing.IsOpen = false;
        }
        CloseTrayPanel();
        var popupPalette = ResolveTopBarPopupPalette();
        var menu = new NonActivatingPopupMenu(
            Surface,
            PlacementMode.Mouse,
            darkSurface: !popupPalette.UseDarkInk,
            palette: popupPalette);
        if (!IsCapsule && hitModule is { } kind)
        {
            AddModuleQuickActions(menu, kind);
        }
        if (IsCapsule && IsSearchEntryEnabled)
            menu.AddItem("搜索应用、文件…", () => Dispatcher.BeginInvoke(TriggerSearch, DispatcherPriority.Input));
        menu.AddItem("在冰蓝桌面中设置…", () => _environment.OpenTopBarSettings(hitModule));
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

    private void AddModuleQuickActions(NonActivatingPopupMenu menu, TopBarModuleKind kind)
    {
        switch (kind)
        {
            case TopBarModuleKind.Volume:
                var volIconOnly = TopBarRules.EffectiveVolumeStyle(_state) == TopBarVolumeStyle.IconOnly;
                menu.AddItem(volIconOnly ? "音量：显示百分比" : "音量：仅显示图标", () =>
                {
                    _state.VolumeStyle = volIconOnly ? TopBarVolumeStyle.IconAndPercent : TopBarVolumeStyle.IconOnly;
                    ApplyTopBarQuickEdit();
                });
                menu.AddItem("打开 Windows 快速设置", () => _environment.OpenQuickSettings(TopBarModuleKind.Volume));
                break;
            case TopBarModuleKind.Network:
                var netIconOnly = TopBarRules.EffectiveNetworkDisplayMode(_state) == TopBarNetworkDisplayMode.IconOnly;
                menu.AddItem(netIconOnly ? "网络：显示文字" : "网络：仅显示图标", () =>
                {
                    _state.NetworkIconOnly = !netIconOnly;
                    ApplyTopBarQuickEdit();
                });
                menu.AddItem("打开 Windows 快速设置", () => _environment.OpenQuickSettings(TopBarModuleKind.Network));
                break;
            case TopBarModuleKind.Battery:
                var batIconOnly = TopBarRules.EffectiveBatteryStyle(_state) == TopBarBatteryStyle.IconOnly;
                menu.AddItem(batIconOnly ? "电量：显示百分比" : "电量：仅显示图标", () =>
                {
                    _state.BatteryStyle = batIconOnly ? TopBarBatteryStyle.IconAndPercent : TopBarBatteryStyle.IconOnly;
                    ApplyTopBarQuickEdit();
                });
                menu.AddItem("打开 Windows 快速设置", () => _environment.OpenQuickSettings(TopBarModuleKind.Battery));
                break;
            case TopBarModuleKind.InputMethod:
                var imeBadgeOnly = TopBarRules.EffectiveInputMethodStyle(_state) == TopBarInputMethodStyle.BadgeOnly;
                menu.AddItem(imeBadgeOnly ? "输入法：显示名称" : "输入法：仅显示徽标", () =>
                {
                    _state.InputMethodStyle = imeBadgeOnly ? TopBarInputMethodStyle.BadgeAndName : TopBarInputMethodStyle.BadgeOnly;
                    ApplyTopBarQuickEdit();
                });
                break;
            case TopBarModuleKind.Weather:
                var weatherStyle = TopBarRules.EffectiveWeatherStyle(_state);
                var (nextWeatherLabel, nextWeatherStyle) = weatherStyle switch
                {
                    TopBarWeatherStyle.Compact => ("天气：显示温度与天气", TopBarWeatherStyle.TempAndCondition),
                    TopBarWeatherStyle.TempAndCondition => ("天气：显示城市与完整信息", TopBarWeatherStyle.Full),
                    _ => ("天气：仅显示温度", TopBarWeatherStyle.Compact)
                };
                menu.AddItem(nextWeatherLabel, () =>
                {
                    _state.WeatherStyle = nextWeatherStyle;
                    ApplyTopBarQuickEdit();
                });
                break;
            case TopBarModuleKind.Performance:
                var perfStyle = TopBarRules.EffectivePerformanceStyle(_state);
                var (nextPerfLabel, nextPerfStyle) = perfStyle switch
                {
                    TopBarPerformanceStyle.CpuOnly => ("性能：显示 CPU 与下载速率", TopBarPerformanceStyle.Compact),
                    TopBarPerformanceStyle.Compact => ("性能：显示全部指标", TopBarPerformanceStyle.Full),
                    _ => ("性能：仅显示 CPU", TopBarPerformanceStyle.CpuOnly)
                };
                menu.AddItem(nextPerfLabel, () =>
                {
                    _state.PerformanceStyle = nextPerfStyle;
                    ApplyTopBarQuickEdit();
                });
                break;
            case TopBarModuleKind.Clock:
                var clockStyle = TopBarRules.EffectiveClockStyle(_state);
                var (nextClockLabel, nextClockStyle) = clockStyle switch
                {
                    TopBarClockStyle.Compact => ("时钟：显示日期与时间", TopBarClockStyle.DateAndTime),
                    TopBarClockStyle.DateAndTime => ("时钟：完整显示（含农历）", TopBarClockStyle.Full),
                    _ => ("时钟：极简显示（周几 + 时间）", TopBarClockStyle.Compact)
                };
                menu.AddItem(nextClockLabel, () =>
                {
                    _state.ClockStyle = nextClockStyle;
                    ApplyTopBarQuickEdit();
                });
                break;
            case TopBarModuleKind.Attention:
                var attentionIconOnly = TopBarRules.EffectiveAttentionStyle(_state) == TopBarAttentionStyle.IconOnly;
                menu.AddItem(attentionIconOnly ? "消息提示：显示应用名称" : "消息提示：仅显示图标", () =>
                {
                    _state.AttentionStyle = attentionIconOnly
                        ? TopBarAttentionStyle.IconAndName
                        : TopBarAttentionStyle.IconOnly;
                    ApplyTopBarQuickEdit();
                });
                break;
            case TopBarModuleKind.TrayOverflow:
                var trayIconOnly = TopBarRules.EffectiveTrayIconOnly(_state);
                menu.AddItem(trayIconOnly ? "托盘：显示文字" : "托盘：仅显示图标", () =>
                {
                    _state.TrayIconOnly = !trayIconOnly;
                    ApplyTopBarQuickEdit();
                });
                if (LeftClickOpensTrayPanel)
                {
                    menu.AddItem("打开 Windows 原生托盘", OpenNativeTrayOverflow);
                }
                menu.AddItem("打开任务栏托盘设置…", () => _environment.OpenSystemSettings("ms-settings:taskbar"));
                if (_environment.IsTaskbarFullHideActive)
                {
                    menu.AddItem("临时显示原生任务栏", () => _environment.RevealNativeTaskbarTemporarily(ActiveMonitorHandle));
                }
                break;
            case TopBarModuleKind.Search:
                var sideIcon = TopBarRules.EffectiveSearchPlacement(_state) == TopBarSearchPlacement.SideIcon;
                menu.AddItem(sideIcon ? "搜索：切换为居中搜索条" : "搜索：切换为放大镜图标", () =>
                {
                    TopBarRules.SetSearchPlacement(_state,
                        sideIcon ? TopBarSearchPlacement.CenterBar : TopBarSearchPlacement.SideIcon);
                    ApplyTopBarQuickEdit();
                });
                break;
        }

        var label = TopBarRules.ModuleLabel(kind);
        menu.AddItem($"隐藏「{label}」", () =>
        {
            TopBarRules.SetModule(_state, kind, false);
            ApplyTopBarQuickEdit();
        });
    }

    private void ApplyTopBarQuickEdit()
    {
        ApplyState();
        _environment.TopBarStateChanged();
    }
}

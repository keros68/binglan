using System.Windows;
using BingLan.App.Interop;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private int _windowsDevicesProbeVersion;

    private void LoadPeripheralBatteryComponentEditor(
        DesktopComponentKind kind,
        DesktopComponentState component)
    {
        PeripheralBatteryHeaderRow.Visibility = kind == DesktopComponentKind.PeripheralBattery
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryHeaderCheckBox.IsChecked = component.ShowPeripheralBatteryHeader;
    }

    private void ApplyPeripheralBatteryComponentSettings(
        DesktopComponentKind kind,
        DesktopComponentState component)
    {
        if (kind == DesktopComponentKind.PeripheralBattery)
        {
            component.ShowPeripheralBatteryHeader = PeripheralBatteryHeaderCheckBox.IsChecked == true;
        }
    }

    private static PeripheralBatterySource ResolvePeripheralBatterySourceTag(string tag) => tag switch
    {
        "WindowsNative" => PeripheralBatterySource.WindowsNative,
        "MyFinderCache" => PeripheralBatterySource.MyFinderCache,
        _ => PeripheralBatterySource.BatteryHub
    };

    private static string DescribePeripheralBatterySourceSwitch(PeripheralBatterySource source) => source switch
    {
        PeripheralBatterySource.WindowsNative => "已切换外设电量来源为本机系统设备",
        PeripheralBatterySource.MyFinderCache => "已切换外设电量来源为本机 MyFinder 缓存",
        _ => "已切换外设电量来源为 BatteryHub"
    };

    private void UpdateWindowsNativePeripheralBatterySection(TopBarState state, bool isWindowsNative)
    {
        TopBarWindowsDevicesSection.Visibility = isWindowsNative ? Visibility.Visible : Visibility.Collapsed;
        if (isWindowsNative)
        {
            _ = RefreshWindowsDevicesProbeAsync(state);
        }
    }

    private async Task RefreshWindowsDevicesProbeAsync(TopBarState state)
    {
        var version = ++_windowsDevicesProbeVersion;
        if (TopBarWindowsDevicesStatusText is not { } statusText)
        {
            return;
        }

        statusText.Text = "状态：正在读取系统设备电量…";
        var snapshot = await Task.Run(() => new WindowsPeripheralBatteryReader().Read());
        if (!IsLoaded || _isClosed || version != _windowsDevicesProbeVersion || !ReferenceEquals(state, _topBarState))
        {
            return;
        }

        statusText.Text = FormatWindowsDevicesStatus(snapshot);
    }

    private async void TopBarWindowsDevicesReload_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        var version = ++_windowsDevicesProbeVersion;
        var started = _maintenance.ForceRefreshPeripheralBattery?.Invoke() == true;
        var snapshot = await Task.Run(() => new WindowsPeripheralBatteryReader().Read());
        if (!IsLoaded || _isClosed || version != _windowsDevicesProbeVersion)
        {
            return;
        }

        TopBarStatusText.Text = !started
            ? "外设电量模块与桌面卡片均未启用，开启后将自动读取"
            : snapshot.Devices.Count == 0
                ? snapshot.ErrorMessage ?? "系统里暂时没有携带电量上报的外设"
                : $"已重新读取 {snapshot.Devices.Count} 个系统外设电量";

        if (ReferenceEquals(state, _topBarState)
            && state.PeripheralBatterySource == PeripheralBatterySource.WindowsNative)
        {
            TopBarWindowsDevicesStatusText.Text = FormatWindowsDevicesStatus(snapshot);
        }
    }

    private static string FormatWindowsDevicesStatus(PeripheralBatterySnapshot snapshot) =>
        snapshot.Devices.Count == 0
            ? snapshot.ErrorMessage ?? "状态：系统里暂时没有携带电量上报的外设"
            : "状态：已读取 " + snapshot.Devices.Count + " 个外设 — " + string.Join("，", snapshot.Devices.Select(device =>
                $"{device.Name} {FormatPeripheralBatteryPercent(device.Percent)}"));

    private static string FormatPeripheralBatteryPercent(int percent) =>
        percent is >= 0 and <= 100 ? $"{percent}%" : "—";
}

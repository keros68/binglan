using System.Windows;
using System.Windows.Controls;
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
        var isPeripheral = kind == DesktopComponentKind.PeripheralBattery;
        PeripheralBatteryCardSettingsSection.Visibility = isPeripheral
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryHeaderRow.Visibility = isPeripheral
            ? Visibility.Visible
            : Visibility.Collapsed;
        PeripheralBatteryHeaderCheckBox.IsChecked = component.ShowPeripheralBatteryHeader;

        if (isPeripheral && _topBarState is { } topBarState)
        {
            _ = UpdatePeripheralBatteryUi(topBarState);
        }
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

    private Task UpdatePeripheralBatteryUi(TopBarState state)
    {
        var path = state.OctansBatteryPath;
        var enabled = !string.IsNullOrEmpty(path);
        TopBarOctansDisable.Visibility = CardOctansDisable.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        TopBarOctansChoose.Content = CardOctansChoose.Content = enabled ? "更换文件" : "选择文件";
        TopBarOctansChoose.ToolTip = CardOctansChoose.ToolTip = path;
        return RefreshWindowsDevicesProbeAsync(state);
    }

    private async void OctansChoose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择 Octans 本地电量文件",
            Filter = "Octans 电量文件 (*.json;*.jsonl)|*.json;*.jsonl",
            DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) == true)
            await SetOctansPathAsync(dialog.FileName);
    }

    private async void OctansDisable_Click(object sender, RoutedEventArgs e) => await SetOctansPathAsync(null);

    internal Task SetOctansPathAsync(string? path)
    {
        if (_topBarState is not { } state) return Task.CompletedTask;
        state.OctansBatteryPath = path;
        ApplyTopBarChange(path is null ? "Octans 电量已停用" : "已选择 Octans 文件");
        return UpdatePeripheralBatteryUi(state);
    }

    private void SetWindowsDevicesStatusText(string text)
    {
        if (TopBarWindowsDevicesStatusText is not null)
        {
            TopBarWindowsDevicesStatusText.Text = text;
        }
        if (CardWindowsDevicesStatusText is not null)
        {
            CardWindowsDevicesStatusText.Text = text;
        }
    }

    private async Task RefreshWindowsDevicesProbeAsync(TopBarState state)
    {
        var version = ++_windowsDevicesProbeVersion;
        if (TopBarWindowsDevicesStatusText is null && CardWindowsDevicesStatusText is null)
        {
            return;
        }

        SetWindowsDevicesStatusText("正在读取外设电量…");
        var reader = new WindowsPeripheralBatteryReader { OctansPath = state.OctansBatteryPath };
        var snapshot = await Task.Run(() => reader.Read());
        if (!IsLoaded || _isClosed || version != _windowsDevicesProbeVersion || !ReferenceEquals(state, _topBarState))
        {
            return;
        }

        SetWindowsDevicesStatusText(FormatWindowsDevicesStatus(snapshot));
    }

    private async void TopBarWindowsDevicesReload_Click(object sender, RoutedEventArgs e)
    {
        if (_topBarState is not { } state)
        {
            return;
        }

        var version = ++_windowsDevicesProbeVersion;
        var started = _maintenance.ForceRefreshPeripheralBattery?.Invoke() == true;
        var reader = new WindowsPeripheralBatteryReader { OctansPath = state.OctansBatteryPath };
        var snapshot = await Task.Run(() => reader.Read());
        if (!IsLoaded || _isClosed || version != _windowsDevicesProbeVersion)
        {
            return;
        }

        TopBarStatusText.Text = !started
            ? "外设电量模块与桌面卡片均未启用，开启后将自动读取"
            : snapshot.Devices.Count == 0
                ? snapshot.ErrorMessage ?? "暂未读到外设电量"
                : $"已重新读取 {snapshot.Devices.Count} 个外设的电量";

        if (ReferenceEquals(state, _topBarState))
        {
            SetWindowsDevicesStatusText(FormatWindowsDevicesStatus(snapshot));
        }
    }

    private static string FormatWindowsDevicesStatus(PeripheralBatterySnapshot snapshot) =>
        snapshot.Devices.Count == 0
            ? snapshot.ErrorMessage ?? "暂未读到外设电量"
            : string.Join("，", snapshot.Devices.Select(device =>
                $"{device.Name} {FormatPeripheralBatteryPercent(device.Percent)}"))
                + (snapshot.ErrorMessage is null ? "" : "。 " + snapshot.ErrorMessage);

    private static string FormatPeripheralBatteryPercent(int percent) =>
        percent is >= 0 and <= 100 ? $"{percent}%" : "—";
}

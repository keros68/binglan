using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void CityAttribution_RequestNavigate(
        object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        _ = Services.ShellLauncher.StartAsync(
            new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
    }

    private async void SearchCity_Click(object sender, RoutedEventArgs e) =>
        await SearchCityAsync();

    private async Task SearchCityAsync()
    {
        CancelSearch();
        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        SearchCityButton.IsEnabled = false;
        ApplyCityButton.IsEnabled = false;
        CityResultsList.ItemsSource = null;
        CityResultsList.Visibility = Visibility.Collapsed;
        CitySearchStatusText.Text = "正在搜索…";

        try
        {
            var outcome = await _citySearchService.SearchAsync(
                CityQueryEditor.Text,
                cancellation.Token);
            if (cancellation.IsCancellationRequested ||
                !ReferenceEquals(_searchCancellation, cancellation))
            {
                return;
            }

            CityResultsList.ItemsSource = outcome.Results;
            // The list only takes room while there is something to choose.
            CityResultsList.Visibility = outcome.Results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CitySearchStatusText.Text = outcome.Message;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 关闭窗口或开始新搜索时安静取消旧请求。
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
            {
                _searchCancellation = null;
                SearchCityButton.IsEnabled = true;
            }
            cancellation.Dispose();
        }
    }

    private void CityQueryEditor_KeyDown(
        object sender,
        System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        _ = SearchCityAsync();
        e.Handled = true;
    }

    private void CityResultsList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) =>
        ApplyCityButton.IsEnabled = CityResultsList.SelectedItem is CitySearchResult;

    private void ApplyCity_Click(object sender, RoutedEventArgs e)
    {
        if (CityResultsList.SelectedItem is not CitySearchResult selected)
        {
            return;
        }

        _applyCity(selected);
        UpdateCurrentCity(selected.DisplayName);
        CitySearchStatusText.Text = "城市已保存，正在刷新天气";
    }

    private void UpdateCurrentCity(string city) =>
        CurrentCityText.Text = string.IsNullOrWhiteSpace(city)
            ? "当前城市：未设置"
            : $"当前城市：{city.Trim()}";

    private void CancelSearch()
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;
    }
}

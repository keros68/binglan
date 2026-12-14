using System.Windows;
using System.Windows.Threading;
using BingLan.App.Themes;
using BingLan.Core.Models;
using RadioButton = System.Windows.Controls.RadioButton;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void PresetRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingExperience || sender is not RadioButton radio || radio.Tag is not string tag)
        {
            return;
        }
        if (Enum.TryParse<DesktopLayoutPreset>(tag, out var preset))
        {
            UpdatePresetPreview(preset);
        }
    }

    // Previews use the same placements as applying a preset, with current card colours.
    private void UpdatePresetPreview(DesktopLayoutPreset preset)
    {
        _previewPreset = preset;
        if (_presetPreviewQueued || _isClosed) return;
        _presetPreviewQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _presetPreviewQueued = false;
            if (_isClosed) return;
            if (!IsPresetPreviewPageVisible())
            {
                _presetPreviewDirty = true;
                return;
            }
            _presetPreviewDirty = false;
            RenderPresetPreviews(_previewPreset);
        }));
    }

    private void RenderPresetPreviews(DesktopLayoutPreset preset)
    {
        var experience = ActiveDesktopExperience;
        var area = GetActiveScreenPreviewWorkAreaDip();
        PresetPreviewImage.Source = ThemePreviewRenderer.RenderPreset(preset, experience, area);
        SnowPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.Snow, experience, area);
        QuietPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.QuietInformation, experience, area);
        GlacierPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.GlacierWorkbench, experience, area);
        ApplePresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.TransparentApple, experience, area);
        CenterClockPresetThumb.Source = ThemePreviewRenderer.RenderPreset(DesktopLayoutPreset.CenterClock, experience, area);
    }

    private Rect GetActiveScreenPreviewWorkAreaDip()
    {
        if (IsMultiScreenActive
            && _multiScreenOptions.FirstOrDefault(option =>
                string.Equals(option.ScreenKey, _activeScreenKey, StringComparison.Ordinal)) is { } selected
            && selected.WorkingArea.HasArea)
        {
            var scale = ScreenProfileAccessor.ResolveScale(selected.Dpi);
            return new Rect(
                selected.WorkingArea.Left / scale,
                selected.WorkingArea.Top / scale,
                selected.WorkingArea.Width / scale,
                selected.WorkingArea.Height / scale);
        }

        return SystemParameters.WorkArea;
    }

    private void ApplyLayout_Click(object sender, RoutedEventArgs e)
    {
        var experience = ActiveDesktopExperience;
        experience.ActivePreset = GetSelectedPreset();
        DesktopExperienceRules.Normalize(experience);
        ApplyActiveLayoutPreset(experience);
        var presetName = DesktopExperienceRules.GetPresetName(experience.ActivePreset);
        LayoutStatusText.Text = IsMultiScreenActive
            ? $"已将“{presetName}”应用到 {ActiveScreenDisplayName()}"
            : $"已应用“{presetName}”";
    }

    private DesktopLayoutPreset GetSelectedPreset()
    {
        if (SnowPresetRadio.IsChecked == true)
        {
            return DesktopLayoutPreset.Snow;
        }
        if (GlacierWorkbenchPresetRadio.IsChecked == true)
        {
            return DesktopLayoutPreset.GlacierWorkbench;
        }
        if (CenterClockPresetRadio.IsChecked == true)
        {
            return DesktopLayoutPreset.CenterClock;
        }
        return TransparentApplePresetRadio.IsChecked == true
            ? DesktopLayoutPreset.TransparentApple
            : DesktopLayoutPreset.QuietInformation;
    }
}

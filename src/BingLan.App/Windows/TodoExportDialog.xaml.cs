using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App.Windows;

/// <summary>
/// Exports to-do items for a chosen date range to the clipboard or a UTF-8 file,
/// defaulting to completed items so users can compile work logs for any period.
/// </summary>
public partial class TodoExportDialog : Window
{
    private const int WmSettingChange = 0x001A;
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly SolidColorBrush CalendarLightBackground = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush CalendarLightForeground = CreateFrozenBrush(0x1F, 0x29, 0x37);

    private readonly TodoWidgetState _state;
    private readonly (Button Button, TodoReportRangePreset Preset)[] _presetButtons;
    private HwndSource? _hwndSource;
    private bool _isUpdatingDates;
    private bool _startInvalid;
    private bool _endInvalid;
    private bool _ignoreStartRollbackTextChange;
    private bool _ignoreEndRollbackTextChange;
    private bool _isSaving;
    private bool _isClosed;
    private TodoRangeReport? _currentReport;

    public TodoExportDialog(TodoWidgetState state)
    {
        _state = state;
        InitializeComponent();
        _presetButtons =
        [
            (ThisWeekPresetButton, TodoReportRangePreset.ThisWeek),
            (LastWeekPresetButton, TodoReportRangePreset.LastWeek),
            (ThisMonthPresetButton, TodoReportRangePreset.ThisMonth),
            (Last7DaysPresetButton, TodoReportRangePreset.Last7Days),
            (Last30DaysPresetButton, TodoReportRangePreset.Last30Days)
        ];

        ApplyTheme();
        AccessibilityThemeManager.HighContrastChanged += ReapplyTheme;
        AccessibilityThemeManager.DarkModeOverrideChanged += ReapplyTheme;
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                _hwndSource = source;
                _hwndSource.AddHook(ThemeMessageHook);
            }
            ApplyTheme();
            FitWorkArea();
        };
        Loaded += (_, _) => FitWorkArea();
        DpiChanged += (_, _) => FitWorkArea();

        WireDatePicker(StartDatePicker, isStart: true);
        WireDatePicker(EndDatePicker, isStart: false);

        ApplyPreset(TodoReportRangePreset.ThisWeek);
    }

    private void WireDatePicker(DatePicker picker, bool isStart)
    {
        picker.DateValidationError += (_, args) =>
        {
            args.ThrowException = false;
            if (TryParseExportDate(args.Text, out var parsed))
            {
                _isUpdatingDates = true;
                try
                {
                    SetInvalidFlag(isStart, false);
                    SetIgnoreRollbackFlag(isStart, false);
                    SetPickerDate(picker, parsed);
                }
                finally
                {
                    _isUpdatingDates = false;
                }
                RefreshPreview(clearStatus: true);
                return;
            }

            SetInvalidFlag(isStart, true);
            SetIgnoreRollbackFlag(isStart, true);
            RefreshPreview(clearStatus: false);
        };
        picker.SelectedDateChanged += (_, _) =>
        {
            SetInvalidFlag(isStart, false);
            SetIgnoreRollbackFlag(isStart, false);
            if (!_isUpdatingDates)
            {
                RefreshPreview(clearStatus: true);
            }
        };
        picker.CalendarOpened += (_, _) =>
        {
            SetInvalidFlag(isStart, false);
            SetIgnoreRollbackFlag(isStart, false);
        };
        picker.PreviewTextInput += (_, _) =>
        {
            SetInvalidFlag(isStart, false);
            SetIgnoreRollbackFlag(isStart, false);
        };
        picker.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            if (_isUpdatingDates)
            {
                return;
            }
            if (ConsumeIgnoreRollbackFlag(isStart))
            {
                return;
            }
            SetInvalidFlag(isStart, false);
            RefreshPreview(clearStatus: true);
        }));
        picker.LostKeyboardFocus += (_, _) =>
        {
            if (!_isUpdatingDates)
            {
                RefreshPreview(clearStatus: false);
            }
        };
        picker.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.Back or Key.Delete)
            {
                SetInvalidFlag(isStart, false);
                SetIgnoreRollbackFlag(isStart, false);
            }
        };
    }

    private void SetInvalidFlag(bool isStart, bool invalid)
    {
        if (isStart)
        {
            _startInvalid = invalid;
        }
        else
        {
            _endInvalid = invalid;
        }
    }

    private void SetIgnoreRollbackFlag(bool isStart, bool ignore)
    {
        if (isStart)
        {
            _ignoreStartRollbackTextChange = ignore;
        }
        else
        {
            _ignoreEndRollbackTextChange = ignore;
        }
    }

    private bool ConsumeIgnoreRollbackFlag(bool isStart)
    {
        if (isStart)
        {
            if (!_ignoreStartRollbackTextChange) return false;
            _ignoreStartRollbackTextChange = false;
            return true;
        }

        if (!_ignoreEndRollbackTextChange) return false;
        _ignoreEndRollbackTextChange = false;
        return true;
    }

    private void ReapplyTheme(object? sender, EventArgs e) => ApplyTheme();

    private void FitWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var ownerHandle = Owner is null
            ? handle
            : new WindowInteropHelper(Owner).Handle;
        var targetHandle = ownerHandle != 0 ? ownerHandle : handle;
        var monitorHandle = targetHandle != 0
            ? BingLan.App.Interop.DockNativeMethods.MonitorFromWindow(
                targetHandle,
                BingLan.App.Interop.DockNativeMethods.MonitorDefaultToNearest)
            : 0;
        var monitors = BingLan.App.Dock.MonitorCatalog.GetAll();
        var monitor = monitors.FirstOrDefault(item => item.MonitorHandle == monitorHandle)
            ?? monitors.FirstOrDefault(item => item.IsPrimary)
            ?? monitors.FirstOrDefault();
        var scale = (monitor?.Dpi ?? 96) / 96d;
        var area = monitor is not null && monitor.WorkingArea.HasArea
            ? new Rect(
                monitor.WorkingArea.Left / scale,
                monitor.WorkingArea.Top / scale,
                monitor.WorkingArea.Width / scale,
                monitor.WorkingArea.Height / scale)
            : SystemParameters.WorkArea;
        MaxWidth = Math.Max(1d, area.Width - 24d);
        MaxHeight = Math.Max(1d, area.Height - 24d);
        MinWidth = Math.Min(380d, MaxWidth);
        MinHeight = Math.Min(320d, MaxHeight);
        Width = Math.Min(Width, MaxWidth);
        if (!double.IsNaN(Height))
        {
            Height = Math.Min(Height, MaxHeight);
        }
        var effectiveWidth = ActualWidth > 0 ? ActualWidth : Width;
        var effectiveHeight = ActualHeight > 0 ? ActualHeight : (double.IsNaN(Height) ? MaxHeight : Height);
        if (Left + effectiveWidth > area.Right)
        {
            Left = Math.Max(area.Left, area.Right - effectiveWidth);
        }
        if (Top + effectiveHeight > area.Bottom)
        {
            Top = Math.Max(area.Top, area.Bottom - effectiveHeight);
        }
        if (Left < area.Left)
        {
            Left = area.Left;
        }
        if (Top < area.Top)
        {
            Top = area.Top;
        }
    }

    private void ApplyTheme()
    {
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled;
        var isDark = AccessibilityThemeManager.IsDarkAppMode && !highContrast;
        var backdropActive = SettingsBackdrop.Apply(this, isDark);
        SettingsPalette.Apply(
            Resources,
            highContrast,
            isDark,
            translucent: backdropActive,
            includeShared: true);
        Resources["ExportCalendarBackgroundBrush"] = highContrast
            ? SystemColors.WindowBrush
            : CalendarLightBackground;
        Resources["ExportCalendarForegroundBrush"] = highContrast
            ? SystemColors.WindowTextBrush
            : CalendarLightForeground;
    }

    private nint ThemeMessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmSettingChange
            && lParam != 0
            && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
        {
            Dispatcher.BeginInvoke(ApplyTheme);
        }
        return 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        AccessibilityThemeManager.HighContrastChanged -= ReapplyTheme;
        AccessibilityThemeManager.DarkModeOverrideChanged -= ReapplyTheme;
        _hwndSource?.RemoveHook(ThemeMessageHook);
        _hwndSource = null;
        base.OnClosed(e);
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (button, preset) in _presetButtons)
        {
            if (ReferenceEquals(button, sender))
            {
                ApplyPreset(preset);
                return;
            }
        }
    }

    private void ApplyPreset(TodoReportRangePreset preset)
    {
        var (start, end) = TodoReportRules.GetPresetRange(preset, DateTime.Today, _state.WeekStartsOnSunday);
        _isUpdatingDates = true;
        try
        {
            _startInvalid = false;
            _endInvalid = false;
            _ignoreStartRollbackTextChange = false;
            _ignoreEndRollbackTextChange = false;
            SetPickerDate(StartDatePicker, start);
            SetPickerDate(EndDatePicker, end);
        }
        finally
        {
            _isUpdatingDates = false;
        }
        RefreshPreview(clearStatus: true);
    }

    private static void SetPickerDate(DatePicker picker, DateTime date)
    {
        if (picker.SelectedDate == date)
        {
            picker.SelectedDate = null;
        }
        picker.SelectedDate = date;
    }

    private void FilterOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }
        RefreshPreview(clearStatus: true);
    }

    private void RefreshPreview(bool clearStatus)
    {
        if (clearStatus)
        {
            SetStatus(string.Empty, isError: false, isSuccess: false);
        }

        var hasStart = TryResolvePickerDate(StartDatePicker, _startInvalid, out var startDate);
        var hasEnd = TryResolvePickerDate(EndDatePicker, _endInvalid, out var endDate);
        if (!hasStart || !hasEnd)
        {
            _currentReport = null;
            CountSummaryText.Text = "日期无效";
            RangeSummaryText.Text = string.Empty;
            PreviewTextBox.Text = string.Empty;
            CopyButton.IsEnabled = false;
            SaveFileButton.IsEnabled = false;
            UpdatePresetHighlight(null, null);
            SetStatus("请输入有效日期，例如 2026-12-07。", isError: true, isSuccess: false);
            return;
        }

        var completedOnly = CompletedOnlyCheckBox.IsChecked != false;
        var report = TodoReportRules.BuildRangeReportResult(_state, startDate, endDate, completedOnly);
        _currentReport = report;
        PreviewTextBox.Text = report.Text;
        RangeSummaryText.Text = $"{report.StartDate:yyyy-MM-dd} ~ {report.EndDate:yyyy-MM-dd}";
        CountSummaryText.Text = completedOnly
            ? $"共 {report.CompletedCount} 项已完成待办"
            : $"共 {report.TotalCount} 项待办（已完成 {report.CompletedCount}，未完成 {report.OpenCount}）";
        CopyButton.IsEnabled = !_isSaving;
        SaveFileButton.IsEnabled = !_isSaving;
        UpdatePresetHighlight(report.StartDate, report.EndDate);
    }

    private void UpdatePresetHighlight(DateTime? start, DateTime? end)
    {
        var today = DateTime.Today;
        var normalStyle = (Style)FindResource("PresetButtonStyle");
        var activeStyle = (Style)FindResource("ActivePresetButtonStyle");
        foreach (var (button, preset) in _presetButtons)
        {
            var (presetStart, presetEnd) = TodoReportRules.GetPresetRange(preset, today, _state.WeekStartsOnSunday);
            button.Style = start == presetStart && end == presetEnd ? activeStyle : normalStyle;
        }
    }

    private bool TryResolvePickerDate(DatePicker picker, bool invalidFlag, out DateTime date)
    {
        date = default;
        if (invalidFlag)
        {
            return false;
        }

        var textBox = FindVisualChild<DatePickerTextBox>(picker);
        if (textBox is null)
        {
            if (picker.SelectedDate is { } initialSelected)
            {
                date = initialSelected.Date;
                return true;
            }
            return false;
        }

        var input = textBox.Text;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        if (TryParseExportDate(input, out date))
        {
            return true;
        }

        return false;
    }

    private static bool TryParseExportDate(string text, out DateTime date)
    {
        date = default;
        var trimmed = text.Trim()
            .Replace('－', '-')
            .Replace('／', '/')
            .Replace('．', '.')
            .Replace('。', '.');
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (DateTime.TryParseExact(
                trimmed,
                ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyy年M月d日"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var exact)
            && exact.Year >= 1990)
        {
            date = exact.Date;
            return true;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.None, out var parsed)
            && parsed.Year >= 1990)
        {
            date = parsed.Date;
            return true;
        }

        return false;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        RefreshPreview(clearStatus: false);
        if (_currentReport is not { } report)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(report.Text);
            SetStatus("已复制到剪贴板", isError: false, isSuccess: true);
        }
        catch (ExternalException)
        {
            SetStatus("剪贴板正被占用，请稍后重试", isError: true, isSuccess: false);
        }
    }

    private async void SaveFile_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving)
        {
            return;
        }

        RefreshPreview(clearStatus: false);
        if (_currentReport is not { } report)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "保存待办导出文件",
            Filter = "Markdown 文件 (*.md)|*.md|纯文本文件 (*.txt)|*.txt",
            DefaultExt = ".md",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = TodoReportRules.BuildRangeFileName(report.StartDate, report.EndDate, report.CompletedOnly)
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var targetPath = dialog.FileName;
        var content = report.Text + Environment.NewLine;
        _isSaving = true;
        CopyButton.IsEnabled = false;
        SaveFileButton.IsEnabled = false;
        SetStatus("正在保存文件…", isError: false, isSuccess: false);
        try
        {
            // Perform file open and write off the WPF dispatcher so slow network or removable
            // destinations cannot freeze the UI thread.
            await Task.Run(() => File.WriteAllText(targetPath, content, Utf8WithoutBom));
            if (!_isClosed)
            {
                SetStatus($"已保存到 {Path.GetFileName(targetPath)}", isError: false, isSuccess: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!_isClosed)
            {
                SetStatus($"保存失败：{exception.Message}", isError: true, isSuccess: false);
            }
        }
        finally
        {
            _isSaving = false;
            if (!_isClosed)
            {
                var canExport = _currentReport is not null;
                CopyButton.IsEnabled = canExport;
                SaveFileButton.IsEnabled = canExport;
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !StartDatePicker.IsDropDownOpen && !EndDatePicker.IsDropDownOpen)
        {
            e.Handled = true;
            Close();
        }
    }

    private void SetStatus(string message, bool isError, bool isSuccess)
    {
        StatusText.Text = message;
        var brushKey = isError
            ? "SettingsDangerTextBrush"
            : isSuccess
                ? "SettingsOkBrush"
                : "IceMutedInkBrush";
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }
            if (FindVisualChild<T>(child) is { } descendant)
            {
                return descendant;
            }
        }
        return null;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

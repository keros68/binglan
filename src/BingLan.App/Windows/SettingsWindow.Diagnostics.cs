using System.IO;
using System.Windows;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void DiagnosticRecordingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingStartup)
        {
            return;
        }

        var enabled = DiagnosticRecordingCheckBox.IsChecked == true;
        _maintenance.SetDiagnosticRecordingEnabled(enabled);
        SetDiagnosticStatus(enabled
            ? "已开启详细诊断录制（重启后自动关闭），复现问题后可点击“复制诊断摘要”或“导出完整日志…”。"
            : "已关闭详细诊断录制。");
    }

    private async void CopyDiagnosticSummary_Click(object sender, RoutedEventArgs e)
    {
        CopyDiagnosticSummaryButton.IsEnabled = false;
        try
        {
            var summary = _maintenance.BuildDiagnosticSummaryAsync is { } buildAsync
                ? await buildAsync()
                : await Task.Run(_maintenance.BuildDiagnosticSummary);
            if (_isClosed)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                SetDiagnosticStatus("暂时无法生成诊断摘要。");
                return;
            }

            System.Windows.Clipboard.SetDataObject(summary, true);
            SetDiagnosticStatus("已复制诊断摘要，可直接粘贴发送。");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            if (!_isClosed)
            {
                SetDiagnosticStatus($"复制诊断摘要失败：{exception.Message}");
            }
        }
        finally
        {
            if (!_isClosed)
            {
                CopyDiagnosticSummaryButton.IsEnabled = true;
            }
        }
    }

    private async void ExportDiagnosticBundle_Click(object sender, RoutedEventArgs e)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var defaultName = $"BingLan-Diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出冰蓝桌面完整诊断日志",
            Filter = "诊断日志压缩包 (*.zip)|*.zip",
            InitialDirectory = Directory.Exists(desktop) ? desktop : string.Empty,
            FileName = defaultName,
            DefaultExt = ".zip",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        ExportDiagnosticBundleButton.IsEnabled = false;
        SetDiagnosticStatus("正在打包脱敏诊断日志…");
        try
        {
            var targetPath = dialog.FileName;
            if (_maintenance.ExportDiagnosticBundleAsync is { } exportAsync)
            {
                await exportAsync(targetPath);
            }
            else
            {
                await Task.Run(() => _maintenance.ExportDiagnosticBundle(targetPath));
            }
            if (_isClosed)
            {
                return;
            }

            TrySelectFileInExplorer(targetPath);
            SetDiagnosticStatus(
                $"已导出完整日志到 {Path.GetFileName(targetPath)}，可作为附件发送至 {DiagnosticReportBuilder.FeedbackEmail}。");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!_isClosed)
            {
                SetDiagnosticStatus($"导出完整日志失败：{exception.Message}");
            }
        }
        finally
        {
            if (!_isClosed)
            {
                ExportDiagnosticBundleButton.IsEnabled = true;
            }
        }
    }

    private async void EmailDiagnosticFeedback_Click(object sender, RoutedEventArgs e)
    {
        EmailDiagnosticFeedbackButton.IsEnabled = false;
        try
        {
            var summary = _maintenance.BuildDiagnosticSummaryAsync is { } buildAsync
                ? await buildAsync()
                : await Task.Run(_maintenance.BuildDiagnosticSummary);
            if (_isClosed)
            {
                return;
            }

            var mailto = DiagnosticReportBuilder.BuildMailtoUri(Services.StartupLog.BuildVersion, summary);
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(mailto) { UseShellExecute = true })?.Dispose();
                SetDiagnosticStatus(
                    $"已打开邮件草稿（收件人 {DiagnosticReportBuilder.FeedbackEmail}）；如需附完整日志，请添加刚导出的压缩包。");
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                TryCopyText(DiagnosticReportBuilder.FeedbackEmail);
                SetDiagnosticStatus(
                    $"未检测到默认邮件程序，已复制反馈邮箱 {DiagnosticReportBuilder.FeedbackEmail}；请用网页邮箱发送并附上导出的完整日志。");
                Services.StartupLog.Write($"打开反馈邮件失败：{exception.Message}");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!_isClosed)
            {
                SetDiagnosticStatus($"准备反馈邮件失败：{exception.Message}");
            }
        }
        finally
        {
            if (!_isClosed)
            {
                EmailDiagnosticFeedbackButton.IsEnabled = true;
            }
        }
    }

    private void SetDiagnosticStatus(string text)
    {
        DiagnosticStatusText.Text = text;
        DiagnosticStatusText.Visibility = string.IsNullOrWhiteSpace(text)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static void TrySelectFileInExplorer(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true
                })?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Services.StartupLog.Write($"打开日志所在文件夹失败：{exception.Message}");
        }
    }

    private static void TryCopyText(string text)
    {
        try
        {
            System.Windows.Clipboard.SetDataObject(text, true);
        }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }
}

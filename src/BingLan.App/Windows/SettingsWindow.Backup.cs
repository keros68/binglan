using System.IO;
using System.Windows;
using BingLan.Core.Themes;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private async void RefreshBackupList()
    {
        try
        {
            var version = ++_backupRefreshVersion;
            PendingRestorePanel.Visibility = File.Exists(_maintenance.PendingRestorePath) ? Visibility.Visible : Visibility.Collapsed;
            var paths = _maintenance.ListBackups();
            var entries = paths.Select(path => new BackupEntry(path)).ToList();
            BackupList.ItemsSource = entries;
            BackupEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (entries.Count == 0)
            {
                return;
            }

            var labels = await Task.Run(() =>
                paths.Select(BackupEntry.FormatLabel).ToArray());
            if (_isClosed || version != _backupRefreshVersion)
            {
                return;
            }

            for (var i = 0; i < entries.Count && i < labels.Length; i++)
            {
                entries[i].Label = labels[i];
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"刷新备份列表失败：{exception.Message}");
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = _maintenance.CreateBackup();
            RefreshBackupList();
            BackupStatusText.Text = $"已备份到 {path}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            BackupStatusText.Text = $"备份未完成：{exception.Message}";
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedItem is not BackupEntry entry)
        {
            BackupStatusText.Text = "请先选择一个备份";
            return;
        }

        ConfirmRestore(entry.Path, entry.Label + " 的备份");
    }

    private void RetryRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_maintenance.PendingRestorePath is { } path) ConfirmRestore(path, "上次待恢复的备份");
    }

    private void KeepCurrent_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _maintenance.KeepCurrentState();
            RefreshBackupList();
            BackupStatusText.Text = "已保留当前设置，待恢复内容已存入备份列表。";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            BackupStatusText.Text = $"暂时无法归档待恢复内容：{exception.Message}";
        }
    }

    private void ConfirmRestore(string path, string label)
    {
        var answer = System.Windows.MessageBox.Show(
            this,
            $"将用{label}替换当前桌面组件、个人内容和设置。当前状态会先另存为备份，随后冰蓝桌面会重新启动。继续吗？",
            "从备份恢复",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _maintenance.RestoreBackup(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            RefreshBackupList();
            BackupStatusText.Text = $"无法使用这个备份：{exception.Message}";
        }
    }

    private void DeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedItem is not BackupEntry entry)
        {
            BackupStatusText.Text = "请先选择一个备份";
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            this,
            $"将删除 {entry.Label} 的备份文件，删除后无法恢复。继续吗？",
            "删除备份",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (!_maintenance.DeleteBackup(entry.Path))
            {
                BackupStatusText.Text = "无法删除这个备份";
                RefreshBackupList();
                return;
            }
            RefreshBackupList();
            BackupStatusText.Text = "已删除备份";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            BackupStatusText.Text = $"删除未完成：{exception.Message}";
        }
    }

    private void ExportTheme_Click(object sender, RoutedEventArgs e)
    {
        var nameDialog = new ThemeExportDialog { Owner = this };
        if (nameDialog.ShowDialog() != true)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出冰蓝桌面主题",
            Filter = $"冰蓝桌面主题 (*{ThemeArchive.FileExtension})|*{ThemeArchive.FileExtension}",
            FileName = nameDialog.ThemeName,
            DefaultExt = ThemeArchive.FileExtension,
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            ThemeStatusText.Text = _maintenance.ExportTheme(dialog.FileName, nameDialog.ThemeName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ThemeStatusText.Text = $"导出未完成：{exception.Message}";
        }
    }

    private async void ImportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入冰蓝桌面主题",
            Filter = $"冰蓝桌面主题 (*{ThemeArchive.FileExtension})|*{ThemeArchive.FileExtension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var preview = _maintenance.ReadTheme(dialog.FileName);
            if (preview.Package is not { } package)
            {
                ThemeStatusText.Text = preview.Error;
                return;
            }

            var confirmDialog = new ThemeImportDialog(package, preview.PreviewPng) { Owner = this };
            if (confirmDialog.ShowDialog() != true)
            {
                return;
            }

            ThemeStatusText.Text = "正在匹配本机应用…";
            var outcome = await _maintenance.ImportTheme(dialog.FileName);
            ThemeStatusText.Text = outcome.Message;
            LoadStyle();
            LoadDockSettings();
            LoadDesktopMode();
            RefreshBackupList();

            if (outcome.MissingSlots.Count > 0)
            {
                new ThemeBindingWizardWindow(outcome.MissingSlots, _maintenance.PinBoundApp) { Owner = this }
                    .ShowDialog();
                LoadDockSettings();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Runtime.InteropServices.COMException)
        {
            ThemeStatusText.Text = $"导入未完成：{exception.Message}";
        }
    }
}

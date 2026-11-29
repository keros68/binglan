using System.Windows;
using System.Windows.Controls;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Lists files that appear in more than one box and returns the ones the user ticked.
/// Only mappings are removed; the files stay where they are.
/// </summary>
internal sealed class DuplicateMappingsDialog : Window
{
    private readonly List<(CheckBox Box, DuplicateMapping Duplicate)> _choices = [];

    internal DuplicateMappingsDialog(IReadOnlyList<DuplicateMapping> duplicates)
    {
        Title = "清理重复项";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BingLan;component/Windows/SettingsTheme.xaml", UriKind.Relative)
        });
        SetResourceReference(BackgroundProperty, "IcePageBrush");
        SetResourceReference(ForegroundProperty, "IceInkBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");

        var list = new StackPanel();
        foreach (var duplicate in duplicates)
        {
            var name = FileMappingService.GetDisplayName(duplicate.KeptMapping);
            var others = string.Join("、", duplicate.Others.Select(box => $"「{box.Title}」"));
            var text = new TextBlock
            {
                Text = $"{name}\n保留在「{duplicate.Keep.Title}」，从{others}移除",
                TextWrapping = TextWrapping.Wrap
            };
            var choice = new CheckBox
            {
                Content = text,
                IsChecked = duplicate.SuggestRemove,
                Margin = new Thickness(0, 0, 0, 10),
                VerticalContentAlignment = VerticalAlignment.Top,
                ToolTip = duplicate.Path
            };
            _choices.Add((choice, duplicate));
            list.Children.Add(choice);
        }

        var hint = new TextBlock
        {
            Text = "只从收纳盒里移除，原文件不动。两个手工整理的盒子之间的重复默认不勾选，可能是你复制过去的。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 14)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "IceMutedInkBrush");

        var cancel = new Button { Content = "取消", IsCancel = true };
        var confirm = new Button { Content = "移除勾选项", IsDefault = true, Margin = new Thickness(10, 0, 0, 0) };
        confirm.SetResourceReference(StyleProperty, "AccentButtonStyle");
        confirm.Click += (_, _) => DialogResult = true;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancel, confirm }
        };

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock { Text = "清理重复项", FontSize = 19, FontWeight = FontWeights.SemiBold },
                hint,
                new ScrollViewer
                {
                    MaxHeight = 360,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = list
                },
                buttons
            }
        };
    }

    internal IReadOnlyList<DuplicateMapping> Selected =>
        _choices.Where(choice => choice.Box.IsChecked == true).Select(choice => choice.Duplicate).ToList();
}

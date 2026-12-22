using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    private void ToggleCapsuleDetails()
    {
        if (_capsuleExpanded)
        {
            CloseTodoFlyout();
            return;
        }
        CloseFlyoutsBeforeOpening();
        var now = DateTime.Now;
        var todoList = _environment.ReadTodoList();
        var carryOver = todoList?.CarryOverIncomplete == true;
        var items = (todoList?.Items ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Text) && TodoService.BelongsToTodayList(item, now, carryOver))
            .ToList();
        var panel = new StackPanel();
        var heading = new DockPanel { Margin = new Thickness(0, 4, 0, 8) };
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        AddTodoButtonToHeading(heading, highContrast, ResolveSystemFlyoutLook(highContrast));
        var date = new TextBlock
        {
            Text = now.ToString("M月d日"), FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        date.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassMutedBrush");
        DockPanel.SetDock(date, System.Windows.Controls.Dock.Right);
        heading.Children.Add(date);
        var title = new TextBlock
        {
            Text = "今日待办", FontSize = 15, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
        heading.Children.Add(title);
        panel.Children.Add(heading);
        _capsuleStatus = new TextBlock
        {
            FontSize = 11, Margin = new Thickness(0, 0, 0, 12)
        };
        _capsuleStatus.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassMutedBrush");
        panel.Children.Add(_capsuleStatus);
        if (items.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "今天没有待办，享受片刻轻松。", FontSize = 12,
                Margin = new Thickness(0, 12, 0, 18)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
            panel.Children.Add(empty);
        }
        else
        {
            var rows = new StackPanel();
            foreach (var item in items)
            {
                var row = CreateTodoRow(item);
                row.Margin = new Thickness(2, 7, 2, 7);
                rows.Children.Add(row);
            }
            var availableHeight = _monitor is { } monitor
                ? MonitorCatalog.GetLiveWorkingArea(monitor).Height / (monitor.Dpi / 96d) - 140d : 300d;
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = Math.Clamp(availableHeight, 48d, 300d),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = rows
            });
        }
        CapsuleBody.Child = panel;
        CapsuleBody.Visibility = Visibility.Visible;
        _capsuleExpanded = true;
        if (_capsuleChevron is { } chevron) chevron.Text = "\uE70E";
        RenderModules();
        CapsuleBody.Measure(new Size(CapsuleExpandedWidth - 2d, double.PositiveInfinity));
        _capsuleExpandedHeight = CapsuleHeight + CapsuleBody.DesiredSize.Height + 18d;
        MorphCapsule(expanding: true, animate: true);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.LeftMouseButton);
        TopBarNativeMethods.ConsumeMouseButtonDown(TopBarNativeMethods.EscapeKey);
    }

    private void MorphCapsule(bool expanding, bool animate)
    {
        var generation = ++_capsuleMorphGeneration;
        var fromWidth = double.IsNaN(Surface.Width) ? Surface.ActualWidth : Surface.Width;
        var fromHeight = double.IsNaN(Surface.Height) ? Surface.ActualHeight : Surface.Height;
        Surface.BeginAnimation(WidthProperty, null);
        Surface.BeginAnimation(HeightProperty, null);
        var targetWidth = expanding ? CapsuleExpandedWidth : _capsuleCompactWidth;
        var targetHeight = expanding ? _capsuleExpandedHeight : CapsuleHeight;
        Surface.Width = targetWidth;
        Surface.Height = targetHeight;
        if (expanding) ApplyCapsuleBounds(targetWidth, targetHeight);

        void Finish()
        {
            if (generation != _capsuleMorphGeneration) return;
            Surface.BeginAnimation(WidthProperty, null);
            Surface.BeginAnimation(HeightProperty, null);
            if (!expanding)
            {
                CapsuleBody.Visibility = Visibility.Collapsed;
                CapsuleBody.Child = null;
                _capsuleStatus = null;
                ApplyCapsuleBounds(targetWidth, targetHeight);
            }
        }

        if (!animate || _closing || !IsVisible || !SystemParameters.ClientAreaAnimation
            || IceBlueDockWindow.Motion != MotionLevel.Standard)
        {
            Finish();
            return;
        }
        var duration = new Duration(TimeSpan.FromMilliseconds(220));
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        Surface.BeginAnimation(WidthProperty, new DoubleAnimation(fromWidth, targetWidth, duration)
        {
            EasingFunction = easing, FillBehavior = FillBehavior.Stop
        });
        var height = new DoubleAnimation(fromHeight, targetHeight, duration)
        {
            EasingFunction = easing, FillBehavior = FillBehavior.Stop
        };
        height.Completed += (_, _) => Finish();
        Surface.BeginAnimation(HeightProperty, height);
    }

    private void ApplyCapsuleBounds(double width, double height)
    {
        if (IsCapsule && !_closing && _monitor is { } monitor)
            _appBar?.Apply(monitor, reserveWorkArea: false, height, width);
    }

    internal bool CapsuleDetailsExpanded => _capsuleExpanded;

    internal FrameworkElement? CapsuleDetailsElement => CapsuleBody.Child as FrameworkElement;

    private void CloseTodoFlyout(bool animate = true)
    {
        _todoFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _todoFlyout = null;
        if (_capsuleExpanded)
        {
            _capsuleExpanded = false;
            if (_capsuleChevron is { } chevron) chevron.Text = "\uE70D";
            MorphCapsule(expanding: false, animate);
        }
        UpdateForegroundTimerInterval();
    }
}

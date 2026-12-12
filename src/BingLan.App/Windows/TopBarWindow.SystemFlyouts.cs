using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

/// <summary>
/// Independent macOS-style system control flyouts for Volume, Battery and Network,
/// anchored directly below their TopBar buttons so users never get jolted by the
/// bottom-right Windows taskbar Quick Settings panel.
/// </summary>
public partial class TopBarWindow
{
    private const string GlyphSpeaker = "\uE767";
    private const string GlyphHeadphone = "\uE7F6";
    private const string GlyphMicrophone = "\uE720";
    private const string GlyphBrightness = "\uE706";
    private const string GlyphLock = "\uE72E";
    private const string GlyphRefresh = "\uE72C";
    private const string GlyphPowerSleep = "\uE708";
    private const string GlyphPowerRestart = "\uE777";
    private const string GlyphPowerSettings = "\uE713";

    private Popup? _volumeFlyout;
    private Popup? _batteryFlyout;
    private Popup? _powerFlyout;
    private int _powerFlyoutGeneration;
    private readonly PowerConfirmStateMachine _powerConfirm = new();
    private DispatcherTimer? _powerConfirmTimer;
    private DispatcherTimer? _shutdownCountdownTimer;
    private Action<string?, bool, bool>? _renderBatteryShutdownSection;
    private bool _batteryShutdownBusy;
    private int _customShutdownMinutes = ScheduledShutdownRules.DefaultCustomMinutes;
    private Popup? _networkFlyout;
    private int _volumeFlyoutGeneration;
    private int _volumeFlyoutSnapshotVersion;
    private int _batteryFlyoutGeneration;
    private int _networkFlyoutGeneration;
    private int _networkActionGeneration;
    private int _networkBusyCount;
    private int _masterVolumeWriteVersion;
    private int _masterMuteWriteVersion;
    private int _brightnessWriteVersion;
    private int _sessionVolumeWriteVersion;
    private int _wheelVolumeWriteVersion;

    internal Popup? VolumeFlyout => _volumeFlyout;
    internal Popup? BatteryFlyout => _batteryFlyout;
    internal Popup? PowerFlyout => _powerFlyout;
    internal Popup? NetworkFlyout => _networkFlyout;

    private bool HasOpenSystemFlyout =>
        _volumeFlyout?.IsOpen == true
        || _batteryFlyout?.IsOpen == true
        || _powerFlyout?.IsOpen == true
        || _networkFlyout?.IsOpen == true
        || HasOpenTrayPanel;

    private bool HasAnySystemFlyoutRef =>
        _volumeFlyout is not null
        || _batteryFlyout is not null
        || _powerFlyout is not null
        || _networkFlyout is not null
        || HasOpenTrayPanel;

    private bool IsSystemFlyoutBusy =>
        _networkBusyCount > 0
        || _powerConfirm.Phase == PowerConfirmPhase.Executing;

    private bool HasAnyOpenFlyout =>
        HasOpenSystemFlyout
        || _todoFlyout?.IsOpen == true
        || _clockFlyout?.IsOpen == true
        || _inputMethodFlyout?.IsOpen == true
        || _peripheralFlyout?.IsOpen == true
        || _lyricsFlyout?.IsOpen == true;

    private void CloseAllHoverToolTips()
    {
        foreach (var element in _modules.Values)
        {
            if (element.ToolTip is ToolTip tip && tip.IsOpen)
            {
                tip.IsOpen = false;
            }
        }
        if (_searchButton?.ToolTip is ToolTip searchTip && searchTip.IsOpen)
        {
            searchTip.IsOpen = false;
        }
    }

    private void CloseSystemFlyouts()
    {
        CloseTrayPanel();
        CloseVolumeFlyout();
        CloseBatteryFlyout();
        ClosePowerFlyout();
        CloseNetworkFlyout();
    }

    private void CloseVolumeFlyout()
    {
        _volumeFlyoutGeneration++;
        _volumeFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _volumeFlyout = null;
        UpdateForegroundTimerInterval();
    }

    private void CloseBatteryFlyout()
    {
        StopShutdownCountdownTimer();
        _renderBatteryShutdownSection = null;
        _batteryFlyoutGeneration++;
        _batteryFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _batteryFlyout = null;
        UpdateForegroundTimerInterval();
    }

    private void StopShutdownCountdownTimer()
    {
        if (_shutdownCountdownTimer is not null)
        {
            _shutdownCountdownTimer.Stop();
            _shutdownCountdownTimer = null;
        }
    }

    private void CloseNetworkFlyout()
    {
        _networkFlyoutGeneration++;
        _networkActionGeneration++;
        _networkFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _networkFlyout = null;
        UpdateForegroundTimerInterval();
    }

    private void ClosePowerFlyout()
    {
        StopPowerConfirmTimer();
        _powerConfirm.Reset();
        _powerFlyoutGeneration++;
        _powerFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _powerFlyout = null;
        UpdateForegroundTimerInterval();
    }

    private void StopPowerConfirmTimer()
    {
        if (_powerConfirmTimer is not null)
        {
            _powerConfirmTimer.Stop();
            _powerConfirmTimer = null;
        }
    }

    private void TryCloseSystemFlyoutsOnOutsideClick(DockNativeMethods.NativePoint cursor)
    {
        TryCloseOnOutsideClick(_volumeFlyout, cursor);
        TryCloseOnOutsideClick(_batteryFlyout, cursor);
        TryCloseOnOutsideClick(_powerFlyout, cursor);
        TryCloseOnOutsideClick(_networkFlyout, cursor);
    }

    private TopBarModuleKind? ResolveSystemFlyoutOwner(Popup flyout) =>
        flyout == _volumeFlyout ? TopBarModuleKind.Volume
        : flyout == _batteryFlyout ? TopBarModuleKind.Battery
        : flyout == _powerFlyout ? TopBarModuleKind.Power
        : flyout == _networkFlyout ? TopBarModuleKind.Network
        : null;

    private sealed record SystemFlyoutLook(
        TopBarFlyoutPalette Palette,
        Color GlassTint,
        Color FallbackSurface,
        Color BorderColor,
        string AccentHex,
        bool AllowBackdropBlur,
        bool UseTextShadow);

    private TopBarSearchPalette? _appliedPopupAppearance;

    private TopBarSearchPalette ResolveTopBarPopupPalette() =>
        TopBarSearchLookRules.ResolveForTopBar(_style, _state);

    private void RefreshPopupAppearance()
    {
        // Only settings changes invalidate the look captured by an open module flyout.
        var appearance = TopBarSearchLookRules.ResolveForTopBar(_style, _state);
        if (_appliedPopupAppearance is { } previous && previous != appearance)
        {
            CloseAllOpenFlyouts(animateTodo: false);
            CloseAllHoverToolTips();
        }
        _appliedPopupAppearance = appearance;
    }

    private SystemFlyoutLook ResolveSystemFlyoutLook(bool highContrast)
    {
        var accentHex = WidgetAppearanceRules.CoerceColorOrDefault(_style.AccentColor, DesktopStyleRules.DefaultAccentColor);
        var unified = ResolveTopBarPopupPalette();
        var allowBlur = !highContrast && unified.AllowBackdropBlur;
        var glassTint = ParseColorOrDefault(unified.GlassTint, Color.FromArgb(0xB8, 0xEC, 0xF6, 0xFF));
        var fallbackSurface = ParseColorOrDefault(unified.FallbackSurface, Color.FromArgb(0xE8, 0xEC, 0xF6, 0xFF));
        var borderColor = ParseColorOrDefault(unified.Border, Color.FromArgb(0x5C, 0xFF, 0xFF, 0xFF));
        var flyoutPalette = new TopBarFlyoutPalette(
            UseDarkInk: unified.UseDarkInk,
            Background: unified.FallbackSurface,
            Border: unified.Border,
            Foreground: unified.Foreground,
            Divider: unified.Divider,
            BadgeBackground: unified.BadgeBackground,
            ActiveBadgeBackground: unified.ActiveRowBackground,
            ActiveRowBackground: unified.ActiveRowBackground,
            HoverRowBackground: unified.HoverRowBackground);
        return new SystemFlyoutLook(
            flyoutPalette,
            glassTint,
            fallbackSurface,
            borderColor,
            accentHex,
            allowBlur,
            UseTextShadow: !highContrast && unified.UseTextShadow);
    }

    private sealed class FlyoutCard : Border
    {
        private readonly DropShadowEffect? _contentShadow;

        internal FlyoutCard(SystemFlyoutLook look)
        {
            if (look.UseTextShadow)
            {
                _contentShadow = PopupGlassBackdrop.InkShadow(look.Palette.UseDarkInk);
            }
        }

        protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
        {
            base.OnVisualChildrenChanged(visualAdded, visualRemoved);
            if (_contentShadow is { } shadow && visualAdded is UIElement { Effect: null } content)
            {
                content.Effect = shadow;
            }
        }
    }

    private static Color ParseColorOrDefault(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
            {
                return c;
            }
        }
        catch
        {
        }
        return fallback;
    }

    private static string FormatArgb(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static PopupBackdropSpec ToBackdropSpec(SystemFlyoutLook look) =>
        new(look.GlassTint, look.FallbackSurface, look.BorderColor, look.AllowBackdropBlur);

    private Popup CreateSystemFlyoutPopup(
        Button anchor,
        Border card,
        SystemFlyoutLook look,
        double preferredWidth,
        Action<Popup> onClosed)
    {
        var onRight = ReferenceEquals(anchor.Parent, RightModules);
        var hostPanel = anchor.Parent as Panel ?? RightModules;
        var horizontalOffset = onRight
            ? -Math.Max(0, preferredWidth - Math.Max(anchor.ActualWidth, 32))
            : -6;
        var flyout = new Popup
        {
            PlacementTarget = anchor,
            Placement = InwardPlacement,
            HorizontalOffset = horizontalOffset,
            VerticalOffset = InwardFlyoutOffset,
            StaysOpen = true,
            AllowsTransparency = true,
            Child = card
        };
        PopupGlassBackdrop? glass = look.AllowBackdropBlur ? new PopupGlassBackdrop(flyout, card, ToBackdropSpec(look)) : null;
        flyout.Closed += (_, _) =>
        {
            glass?.Dispose();
            glass = null;
            onClosed(flyout);
            if (flyout.Parent is Panel parent)
            {
                parent.Children.Remove(flyout);
            }
            UpdateForegroundTimerInterval();
        };
        hostPanel.Children.Add(flyout);
        return flyout;
    }

    private Border CreateSystemFlyoutCard(bool highContrast, SystemFlyoutLook look, double width)
    {
        return new FlyoutCard(look)
        {
            Width = width,
            Background = highContrast ? SystemColors.WindowBrush : FrozenBrush(look.Palette.Background),
            BorderBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(look.Palette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 12, 12, 10),
            SnapsToDevicePixels = true
        };
    }

    // ---------------------------------------------------------------- 共享浮层控件辅助

    private ScrollViewer CreateFlyoutScrollViewer(UIElement content, double maxHeight, Brush inkBrush, bool highContrast)
    {
        var scroller = new ScrollViewer
        {
            MaxHeight = maxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content
        };
        if (!highContrast && TryFindResource("CardScrollViewerStyle") is Style cardScrollStyle)
        {
            scroller.Style = cardScrollStyle;
        }
        scroller.Resources["PrimaryTextBrush"] = inkBrush;
        return scroller;
    }

    private static FrameworkElement BuildFlyoutLoadingContent(
        string title,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette)
    {
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var panel = new StackPanel { Margin = new Thickness(4, 0, 4, 4) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "正在读取系统状态…",
            Foreground = inkBrush,
            Opacity = highContrast ? 1.0 : 0.68,
            FontSize = 12
        });
        return panel;
    }

    private static Border CreateFlyoutDivider(bool highContrast, TopBarFlyoutPalette flyoutPalette) => new()
    {
        Height = 1,
        Margin = new Thickness(4, 6, 4, 6),
        Background = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Divider)
    };

    private static TextBlock CreateFlyoutSectionLabel(string text, Brush inkBrush, double opacity) => new()
    {
        Text = text,
        Foreground = inkBrush,
        Opacity = opacity,
        FontSize = 11,
        FontWeight = FontWeights.Medium,
        Margin = new Thickness(6, 2, 6, 4)
    };

    private static Button CreateFlyoutFooterButton(
        string text,
        string automationName,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        Brush inkBrush,
        Action onClick)
    {
        var button = CreateInputMethodActionButton(
            highContrast,
            isActive: false,
            flyoutPalette,
            new TextBlock
            {
                Text = text,
                Foreground = inkBrush,
                Opacity = highContrast ? 1.0 : 0.86,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            },
            automationName);
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Button CreateFlyoutIconButton(
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        UIElement content,
        double size,
        string automationName)
    {
        var hoverBg = highContrast ? SystemColors.HighlightBrush : FrozenBrush(flyoutPalette.HoverRowBackground);
        var shellFactory = new FrameworkElementFactory(typeof(Border));
        shellFactory.Name = "Shell";
        shellFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        shellFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        shellFactory.SetValue(Border.SnapsToDevicePixelsProperty, true);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        shellFactory.AppendChild(presenter);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = shellFactory };
        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "Shell"));
        template.Triggers.Add(hoverTrigger);

        var button = new Button
        {
            Template = template,
            Width = size,
            Height = size,
            Cursor = Cursors.Hand,
            Content = content
        };
        AutomationProperties.SetName(button, automationName);
        return button;
    }

    private static Slider CreateFlyoutSlider(
        int initialValue,
        bool highContrast,
        TopBarFlyoutPalette flyoutPalette,
        string accentHex,
        string automationName) =>
        CreateFlyoutSlider(initialValue, highContrast, flyoutPalette.UseDarkInk, accentHex, automationName);

    /// <summary>The flyout slider style, shared with the Dock control center.</summary>
    internal static Slider CreateFlyoutSlider(
        int initialValue,
        bool highContrast,
        bool useDarkInk,
        string accentHex,
        string automationName)
    {
        var trackBrushExpr = highContrast
            ? "{DynamicResource {x:Static SystemColors.ControlBrushKey}}"
            : useDarkInk ? "#2E122C44" : "#34FFFFFF";
        var accentBrushExpr = highContrast
            ? "{DynamicResource {x:Static SystemColors.HighlightBrushKey}}"
            : accentHex;
        var thumbFillExpr = highContrast
            ? "{DynamicResource {x:Static SystemColors.WindowBrushKey}}"
            : "#FFFFFF";
        var thumbStrokeExpr = highContrast
            ? "{DynamicResource {x:Static SystemColors.WindowTextBrushKey}}"
            : accentHex;
        var xaml = $$"""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 TargetType="Slider">
  <Grid VerticalAlignment="Center">
    <Border Height="4" CornerRadius="2" Background="{{trackBrushExpr}}" VerticalAlignment="Center"/>
    <Track x:Name="PART_Track">
      <Track.DecreaseRepeatButton>
        <RepeatButton Command="Slider.DecreaseLarge">
          <RepeatButton.Template>
            <ControlTemplate TargetType="RepeatButton">
              <Border Height="4" CornerRadius="2" Background="{{accentBrushExpr}}" VerticalAlignment="Center"/>
            </ControlTemplate>
          </RepeatButton.Template>
        </RepeatButton>
      </Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton>
        <RepeatButton Command="Slider.IncreaseLarge">
          <RepeatButton.Template>
            <ControlTemplate TargetType="RepeatButton">
              <Border Height="4" Background="Transparent" VerticalAlignment="Center"/>
            </ControlTemplate>
          </RepeatButton.Template>
        </RepeatButton>
      </Track.IncreaseRepeatButton>
      <Track.Thumb>
        <Thumb Width="14" Height="14">
          <Thumb.Template>
            <ControlTemplate TargetType="Thumb">
              <Ellipse Fill="{{thumbFillExpr}}" Stroke="{{thumbStrokeExpr}}" StrokeThickness="1.5"/>
            </ControlTemplate>
          </Thumb.Template>
        </Thumb>
      </Track.Thumb>
    </Track>
  </Grid>
</ControlTemplate>
""";
        var sliderTemplate = (ControlTemplate)XamlReader.Parse(xaml);

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = TopBarControlRules.ClampPercent(initialValue),
            SmallChange = 2,
            LargeChange = 10,
            IsMoveToPointEnabled = true,
            IsSnapToTickEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 22,
            Cursor = Cursors.Hand,
            Template = sliderTemplate
        };
        slider.PreviewMouseWheel += (_, args) =>
        {
            args.Handled = true;
            slider.Value = TopBarControlRules.AdjustVolumeByWheelDelta((int)Math.Round(slider.Value), args.Delta);
        };
        AutomationProperties.SetName(slider, automationName);
        return slider;
    }

    private static string VolumeGlyphFor(int percent, bool muted) =>
        muted ? GlyphVolumeMuted : percent switch
        {
            <= 0 => GlyphVolume0,
            <= 33 => GlyphVolume1,
            <= 66 => GlyphVolume2,
            _ => GlyphVolume3
        };

    private static string WifiGlyphForQuality(int? quality) =>
        TopBarModuleRules.WifiSignalBars(quality) switch
        {
            1 => GlyphWifi1,
            2 => GlyphWifi2,
            3 => GlyphWifi3,
            _ => GlyphWifi
        };

    private static bool LooksLikeHeadphone(string name) =>
        name.Contains("耳机", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Headphone", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Headset", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Earbud", StringComparison.OrdinalIgnoreCase)
        || name.Contains("AirPods", StringComparison.OrdinalIgnoreCase);
}

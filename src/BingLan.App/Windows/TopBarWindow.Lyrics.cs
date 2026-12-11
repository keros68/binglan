using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BingLan.App.Interop;
using BingLan.Core.Models;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

/// <summary>
/// TopBar SMTC now-playing module and playback control flyout. Driven by SMTC events only; the
/// marquee for a long title runs while this bar is visible and playback is active.
/// The members keep the persisted <see cref="TopBarModuleKind.Lyrics"/> name.
/// </summary>
public partial class TopBarWindow
{
    private const double LyricClipWidth = 240d;
    private const string GlyphMusicNote = "\uE8D6";
    private const string GlyphMediaPlay = "\uE768";
    private const string GlyphMediaPause = "\uE769";
    private const string GlyphMediaPrevious = "\uE892";
    private const string GlyphMediaNext = "\uE893";

    private TextBlock? _lyricIcon;
    private Grid? _lyricClipHost;
    private TextBlock? _lyricText;
    private TranslateTransform? _lyricShift;
    private double _lyricScrollOverflow = -1d;

    private Popup? _lyricsFlyout;
    private TextBlock? _lyricsFlyoutStatusText;
    private TextBlock? _lyricsFlyoutTitleText;
    private TextBlock? _lyricsFlyoutArtistText;
    private TextBlock? _lyricsFlyoutPlayPauseGlyph;
    private Button? _lyricsFlyoutPrevButton;
    private Button? _lyricsFlyoutPlayPauseButton;
    private Button? _lyricsFlyoutNextButton;

    internal Popup? LyricsFlyout => _lyricsFlyout;

    private void AddLyricsModule(StackPanel panel)
    {
        if (!TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Lyrics))
        {
            return;
        }

        var icon = new TextBlock
        {
            FontFamily = StatusIconFont,
            FontSize = 13.5,
            Text = GlyphMusicNote,
            Tag = IconTag,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");

        var text = CreateValueText();
        text.TextTrimming = TextTrimming.None;
        text.Width = double.NaN;
        text.MinWidth = LyricClipWidth;
        var shift = new TranslateTransform();
        text.RenderTransform = shift;

        // Horizontal StackPanel lets _lyricText arrange at Math.Max(LyricClipWidth, desiredWidth)
        // with no local LayoutClip, while _lyricClipHost clips the post-transform visual to 240 DIP.
        var track = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        track.Children.Add(text);

        var clip = new Grid
        {
            Width = LyricClipWidth,
            ClipToBounds = true,
            Margin = new Thickness(6, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        clip.Children.Add(track);

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(icon);
        content.Children.Add(clip);

        var button = new Button
        {
            Style = (Style)Resources["ModuleButton"],
            Content = content,
            Focusable = true
        };
        AutomationProperties.SetName(button, "正在播放模块，点击打开播放控制");
        var toolTip = CreateGlassToolTip();
        AttachHoverToolTip(button, toolTip);
        button.ToolTip = toolTip;
        button.Click += (_, _) => ToggleLyricsFlyout(button);

        _lyricIcon = icon;
        _lyricClipHost = clip;
        _lyricText = text;
        _lyricShift = shift;
        _lyricScrollOverflow = -1d;

        _modules[TopBarModuleKind.Lyrics] = button;
        panel.Children.Add(button);

        ApplyLyricAlignment();
        RenderLyricsModule();
    }

    private void ApplyLyricAlignment()
    {
        if (_lyricText is null)
        {
            return;
        }

        _lyricText.TextAlignment = TopBarRules.EffectiveLyricAlignment(_state) switch
        {
            TopBarLyricAlignment.Center => TextAlignment.Center,
            TopBarLyricAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };
    }

    internal void RenderLyricsModule()
    {
        if (_closing)
        {
            return;
        }

        if (_lyricText is null || _lyricClipHost is null || _lyricIcon is null
            || !TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Lyrics))
        {
            StopLyricMarquee();
            return;
        }

        ApplyLyricAlignment();

        var snapshot = _environment.ReadMediaSnapshot();
        var hasTrack = snapshot.HasSession
            && snapshot.Status != SmtcPlaybackStatus.Closed
            && !string.IsNullOrWhiteSpace(snapshot.Title);
        var isPlaying = hasTrack && snapshot.Status == SmtcPlaybackStatus.Playing;

        if (!hasTrack)
        {
            _lyricText.Text = string.Empty;
            _lyricClipHost.Visibility = Visibility.Collapsed;
            _lyricIcon.Opacity = 0.68;
            StopLyricMarquee();

            if (_modules.TryGetValue(TopBarModuleKind.Lyrics, out var idleElement))
            {
                SetModuleGlassToolTip(idleElement, "当前无正在播放的媒体（点击查看播放控制）");
            }
            UpdateLyricsFlyoutContent(snapshot);
            return;
        }

        var displayText = NowPlayingTitleRules.Format(snapshot.Artist, snapshot.Title);

        _lyricClipHost.Visibility = Visibility.Visible;
        _lyricIcon.Opacity = isPlaying ? 0.92 : 0.68;
        _lyricText.Opacity = isPlaying ? 1.0 : 0.72;
        if (!string.Equals(_lyricText.Text, displayText, StringComparison.Ordinal))
        {
            _lyricText.Text = displayText;
            _lyricScrollOverflow = -1d;
        }

        if (_modules.TryGetValue(TopBarModuleKind.Lyrics, out var activeElement))
        {
            var statusLabel = isPlaying ? "播放中" : "已暂停";
            SetModuleGlassToolTip(activeElement, $"{displayText}（{statusLabel}）");
        }

        var allowMarquee = IsVisible
            && isPlaying
            && _style.Motion != MotionLevel.Reduced
            && SystemParameters.ClientAreaAnimation;
        UpdateLyricMarquee(allowMarquee);
        UpdateLyricsFlyoutContent(snapshot);
    }

    private void UpdateLyricMarquee(bool allowScroll)
    {
        if (_lyricText is null || _lyricShift is null)
        {
            return;
        }

        if (!allowScroll)
        {
            StopLyricMarquee();
            return;
        }

        var height = _lyricText.ActualHeight > 0 ? _lyricText.ActualHeight : BarHeight;
        _lyricText.Measure(new Size(double.PositiveInfinity, height));
        var overflow = _lyricText.DesiredSize.Width - LyricClipWidth;
        if (overflow <= 1d)
        {
            StopLyricMarquee();
            return;
        }

        if (Math.Abs(_lyricScrollOverflow - overflow) < 0.5d && _lyricShift.HasAnimatedProperties)
        {
            return;
        }

        _lyricScrollOverflow = overflow;
        var scrollSeconds = Math.Clamp(overflow / 40d, 1.5d, 8d);
        var hold = TimeSpan.FromSeconds(1.5);
        var scroll = TimeSpan.FromSeconds(scrollSeconds);

        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(hold + scroll + hold + scroll + hold),
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(animation, 30);
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(hold)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(hold + scroll)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(hold + scroll + hold)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(hold + scroll + hold + scroll)));
        _lyricShift.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void StopLyricMarquee()
    {
        if (_lyricShift is null)
        {
            return;
        }

        _lyricScrollOverflow = -1d;
        _lyricShift.BeginAnimation(TranslateTransform.XProperty, null);
        _lyricShift.X = 0d;
    }

    private void OnLyricsWindowVisibilityChanged(bool visible)
    {
        if (!visible)
        {
            StopLyricMarquee();
            CloseLyricsFlyout();
            return;
        }

        if (_lyricText is not null)
        {
            RenderLyricsModule();
        }
    }

    private void CleanupLyricsModule()
    {
        StopLyricMarquee();
        CloseLyricsFlyout();
        _lyricIcon = null;
        _lyricClipHost = null;
        _lyricText = null;
        _lyricShift = null;
    }

    // ---------------------------------------------------------------- 媒体播放控制浮层

    private void ToggleLyricsFlyout(Button button)
    {
        if (_lyricsFlyout?.IsOpen == true)
        {
            CloseLyricsFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        const double width = 276d;
        var card = CreateSystemFlyoutCard(highContrast, look, width);
        card.Child = BuildLyricsFlyoutContent(highContrast, look.Palette);

        var flyout = CreateSystemFlyoutPopup(button, card, look, width, closed =>
        {
            if (ReferenceEquals(_lyricsFlyout, closed))
            {
                ClearLyricsFlyoutRefs();
            }
        });
        _lyricsFlyout = flyout;

        // Open first: the content update skips a flyout that is not open.
        flyout.IsOpen = true;
        UpdateLyricsFlyoutContent(_environment.ReadMediaSnapshot());
        OnFlyoutOpened();
    }

    private FrameworkElement BuildLyricsFlyoutContent(bool highContrast, TopBarFlyoutPalette flyoutPalette)
    {
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var mutedOpacity = highContrast ? 1.0 : 0.72;
        var root = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
        _lyricsFlyoutStatusText = new TextBlock
        {
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(_lyricsFlyoutStatusText, System.Windows.Controls.Dock.Right);
        header.Children.Add(_lyricsFlyoutStatusText);
        header.Children.Add(new TextBlock
        {
            Text = "正在播放",
            Foreground = inkBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        _lyricsFlyoutTitleText = new TextBlock
        {
            Foreground = inkBrush,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 0, 4, 2)
        };
        root.Children.Add(_lyricsFlyoutTitleText);

        _lyricsFlyoutArtistText = new TextBlock
        {
            Foreground = inkBrush,
            Opacity = mutedOpacity,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 0, 4, 4)
        };
        root.Children.Add(_lyricsFlyoutArtistText);

        var controlsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 6)
        };

        var prevGlyph = CreateMediaControlGlyph(GlyphMediaPrevious, inkBrush, fontSize: 14);
        _lyricsFlyoutPrevButton = CreateFlyoutIconButton(
            highContrast,
            flyoutPalette,
            prevGlyph,
            size: 36,
            automationName: "上一曲");
        _lyricsFlyoutPrevButton.Margin = new Thickness(0, 0, 12, 0);
        _lyricsFlyoutPrevButton.ToolTip = "上一曲";
        _lyricsFlyoutPrevButton.Click += (_, _) => _environment.SendMediaCommand(SmtcCommand.Previous);
        controlsRow.Children.Add(_lyricsFlyoutPrevButton);

        _lyricsFlyoutPlayPauseGlyph = CreateMediaControlGlyph(GlyphMediaPlay, inkBrush, fontSize: 16);
        _lyricsFlyoutPlayPauseButton = CreateFlyoutIconButton(
            highContrast,
            flyoutPalette,
            _lyricsFlyoutPlayPauseGlyph,
            size: 40,
            automationName: "播放或暂停");
        _lyricsFlyoutPlayPauseButton.Margin = new Thickness(0, 0, 12, 0);
        _lyricsFlyoutPlayPauseButton.ToolTip = "播放 / 暂停";
        _lyricsFlyoutPlayPauseButton.Click += (_, _) => _environment.SendMediaCommand(SmtcCommand.TogglePlayPause);
        controlsRow.Children.Add(_lyricsFlyoutPlayPauseButton);

        var nextGlyph = CreateMediaControlGlyph(GlyphMediaNext, inkBrush, fontSize: 14);
        _lyricsFlyoutNextButton = CreateFlyoutIconButton(
            highContrast,
            flyoutPalette,
            nextGlyph,
            size: 36,
            automationName: "下一曲");
        _lyricsFlyoutNextButton.ToolTip = "下一曲";
        _lyricsFlyoutNextButton.Click += (_, _) => _environment.SendMediaCommand(SmtcCommand.Next);
        controlsRow.Children.Add(_lyricsFlyoutNextButton);

        root.Children.Add(controlsRow);
        root.Children.Add(CreateFlyoutDivider(highContrast, flyoutPalette));
        root.Children.Add(CreateFlyoutFooterButton(
            "正在播放设置…",
            "打开顶栏正在播放设置",
            highContrast,
            flyoutPalette,
            inkBrush,
            () =>
            {
                CloseLyricsFlyout();
                _environment.OpenTopBarSettings(TopBarModuleKind.Lyrics);
            }));
        return root;
    }

    private void UpdateLyricsFlyoutContent(SmtcMediaSnapshot snapshot)
    {
        if (_lyricsFlyout is not { IsOpen: true }
            || _lyricsFlyoutStatusText is null
            || _lyricsFlyoutTitleText is null
            || _lyricsFlyoutArtistText is null
            || _lyricsFlyoutPlayPauseGlyph is null
            || _lyricsFlyoutPrevButton is null
            || _lyricsFlyoutPlayPauseButton is null
            || _lyricsFlyoutNextButton is null)
        {
            return;
        }

        var hasSession = snapshot.HasSession && snapshot.Status != SmtcPlaybackStatus.Closed;
        var hasTrack = hasSession && !string.IsNullOrWhiteSpace(snapshot.Title);
        var isPlaying = hasSession && snapshot.Status == SmtcPlaybackStatus.Playing;

        _lyricsFlyoutStatusText.Text = !hasSession
            ? "无媒体"
            : isPlaying ? "播放中" : "已暂停";

        _lyricsFlyoutTitleText.Text = hasTrack ? snapshot.Title.Trim() : "当前无正在播放的媒体";
        _lyricsFlyoutTitleText.ToolTip = hasTrack ? snapshot.Title.Trim() : null;

        var subtitle = BuildArtistAlbumSubtitle(snapshot);
        _lyricsFlyoutArtistText.Text = hasTrack
            ? (subtitle.Length > 0 ? subtitle : "未知歌手")
            : "打开音乐或视频播放器后自动同步";
        _lyricsFlyoutArtistText.ToolTip = subtitle.Length > 0 ? subtitle : null;

        _lyricsFlyoutPlayPauseGlyph.Text = isPlaying ? GlyphMediaPause : GlyphMediaPlay;
        AutomationProperties.SetName(_lyricsFlyoutPlayPauseButton, isPlaying ? "暂停" : "播放");
        _lyricsFlyoutPrevButton.IsEnabled = hasSession;
        _lyricsFlyoutPlayPauseButton.IsEnabled = hasSession;
        _lyricsFlyoutNextButton.IsEnabled = hasSession;
        var controlOpacity = hasSession ? 1.0 : 0.4;
        _lyricsFlyoutPrevButton.Opacity = controlOpacity;
        _lyricsFlyoutPlayPauseButton.Opacity = controlOpacity;
        _lyricsFlyoutNextButton.Opacity = controlOpacity;
    }

    private void CloseLyricsFlyout()
    {
        _lyricsFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        ClearLyricsFlyoutRefs();
        UpdateForegroundTimerInterval();
    }

    private void ClearLyricsFlyoutRefs()
    {
        _lyricsFlyout = null;
        _lyricsFlyoutStatusText = null;
        _lyricsFlyoutTitleText = null;
        _lyricsFlyoutArtistText = null;
        _lyricsFlyoutPlayPauseGlyph = null;
        _lyricsFlyoutPrevButton = null;
        _lyricsFlyoutPlayPauseButton = null;
        _lyricsFlyoutNextButton = null;
    }

    private static TextBlock CreateMediaControlGlyph(string glyph, Brush inkBrush, double fontSize) => new()
    {
        Text = glyph,
        FontFamily = StatusIconFont,
        FontSize = fontSize,
        Foreground = inkBrush,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static string BuildArtistAlbumSubtitle(SmtcMediaSnapshot snapshot)
    {
        var artist = snapshot.Artist.Trim();
        var album = snapshot.Album.Trim();
        if (artist.Length > 0 && album.Length > 0)
        {
            return $"{artist} · {album}";
        }
        return artist.Length > 0 ? artist : album;
    }
}

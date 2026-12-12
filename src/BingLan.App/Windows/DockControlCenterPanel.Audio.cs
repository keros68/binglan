using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

internal sealed partial class DockControlCenterPanel
{
    private IDisposable? _audioSubscription;
    private Slider? _volumeSlider;
    private Border? _volumeMuteButton;
    private Border? _volumeTile;
    private TextBlock? _volumeStatus;
    private bool _syncingAudio;
    private bool _audioClosed;
    private bool _volumeWritePending;
    private bool _audioRefreshPending;
    private bool _renderAfterDrag;
    private long _audioReadVersion;
    private int _audioChangeQueued;

    private bool IsVolumeDragging => _volumeSlider?.IsMouseCaptureWithin == true;

    private void FinishVolumeDrag()
    {
        if (_audioClosed || IsVolumeDragging) return;
        if (_renderAfterDrag) Render();
        if (_audioRefreshPending) _ = RefreshAudioAsync();
    }

    private void OnAudioChanged()
    {
        if (_root.Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _audioChangeQueued, 1) != 0) return;
        _ = _root.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _audioChangeQueued, 0);
            if (!_audioClosed) _ = RefreshAudioAsync();
        });
    }

    private async Task RefreshAudioAsync()
    {
        if (_audioClosed) return;
        if (_volumeWritePending || IsVolumeDragging)
        {
            _audioRefreshPending = true;
            return;
        }
        _audioRefreshPending = false;
        var readVersion = ++_audioReadVersion;
        var writeVersion = _volumeWriteVersion;
        try
        {
            var fresh = await _services.Environment.ReadAudioSnapshotAsync();
            if (_audioClosed || readVersion != _audioReadVersion) return;
            if (_volumeWritePending || writeVersion != _volumeWriteVersion || IsVolumeDragging)
            {
                _audioRefreshPending = true;
                return;
            }
            var previous = _audio;
            ApplyAudioSnapshot(fresh);
            if (previous is null || previous.Available != fresh.Available
                || (_page == Page.Sound && (previous.DefaultDeviceId != fresh.DefaultDeviceId
                    || !previous.Devices.SequenceEqual(fresh.Devices)
                    || !(previous.InputDevices ?? []).SequenceEqual(fresh.InputDevices ?? []))))
            {
                Render();
            }
            else UpdateAudioVisuals();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"控制中心音量读取失败：{exception}");
        }
    }

    private void ApplyAudioSnapshot(TopBarAudioSnapshot audio)
    {
        _audio = audio;
        _snapshot = _snapshot with
        {
            VolumePercent = audio.Available ? audio.MasterPercent : null,
            SpeakerMuted = audio.Available ? audio.MasterMuted : null
        };
    }

    private void UpdateAudioVisuals()
    {
        if (_audioClosed || _audio is not { } audio) return;
        var status = DockControlCenterRules.StatusText(DockControlCenterRules.Volume, _snapshot, DateTimeOffset.Now);
        if (_volumeStatus is { } label) label.Text = status ?? string.Empty;
        if (_volumeTile is { } tile)
        {
            tile.Background = DockControlCenterRules.IsOn(DockControlCenterRules.Volume, _snapshot) ? _onBrush : _tileBrush;
            AutomationProperties.SetName(tile, $"音量：{status}");
        }
        if (_volumeMuteButton is { } mute)
        {
            if (mute.Child is TextBlock glyph) glyph.Text = audio.MasterMuted ? GlyphSpeakerMuted : "";
            AutomationProperties.SetName(mute, audio.MasterMuted ? "取消静音" : "静音");
        }
        if (_volumeSlider is not { } slider || IsVolumeDragging) return;
        _syncingAudio = true;
        try { slider.Value = audio.MasterPercent; }
        finally { _syncingAudio = false; }
    }
}

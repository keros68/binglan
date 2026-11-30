using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Audio-switch card with two rows: the top row shows the computer's
/// current default output and cycles it through the active speakers and
/// headsets on click; the bottom row does the same for the default input
/// (microphone). The device lists are never stored — they are enumerated
/// live from the system (and refreshed by endpoint change notifications),
/// so the same card works on any machine. The only persisted device data
/// is the owner's two exclusion lists.
/// </summary>
public partial class AudioSwitchWidgetWindow : WidgetWindowBase
{
    private readonly DispatcherTimer _changeTimer;
    private bool _isSyncingTitle;

    public AudioSwitchWidgetWindow(AudioSwitchWidgetState state)
    {
        State = state;
        InitializeComponent();
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        if (Height < 176)
        {
            // Cards seeded by the single-row build carry its shorter
            // height; the input row needs the taller frame once. The
            // grown height is what CaptureState persists from here on.
            Height = 176;
        }
        WidgetCornerRadius = state.CornerRadius;

        TitleEditor.Text = state.Title;
        RefreshAudio();

        _changeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _changeTimer.Tick += (_, _) =>
        {
            _changeTimer.Stop();
            var previousTitle = State.Title;
            CommitTitle();
            NotifyStateChanged();
            if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
            {
                NotifyTitleChanged();
            }
        };

        AudioDeviceService.Shared.DevicesChanged += OnDevicesChanged;
        IsVisibleChanged += (_, e) =>
        {
            // Belt and braces: whatever the notification channel missed
            // while the card was away, re-reading on appearance fixes.
            if (e.NewValue is true)
            {
                RefreshAudio();
            }
        };
    }

    public AudioSwitchWidgetState State { get; }

    protected override System.Windows.Controls.TextBox? TitleEditorBox => TitleEditor;

    public override bool ApplyWidgetTitle(string? title, IEnumerable<string>? otherSameKindTitles = null)
    {
        var committed = WidgetTitleRules.CommitUniqueTitle(
            title,
            EditableWidgetTitleKind.AudioSwitch,
            otherSameKindTitles ?? SameKindOtherTitles?.Invoke());
        var changed = !string.Equals(State.Title, committed, StringComparison.Ordinal);
        State.Title = committed;
        if (!string.Equals(TitleEditor.Text, committed, StringComparison.Ordinal))
        {
            _isSyncingTitle = true;
            try
            {
                TitleEditor.Text = committed;
            }
            finally
            {
                _isSyncingTitle = false;
            }
        }
        if (changed)
        {
            NotifyStateChanged();
            NotifyTitleChanged();
        }
        return changed;
    }

    protected override void CommitTitleEdit()
    {
        var previousTitle = State.Title;
        CommitNow();
        _isSyncingTitle = true;
        try
        {
            TitleEditor.Text = State.Title;
        }
        finally
        {
            _isSyncingTitle = false;
        }
        if (!string.Equals(previousTitle, State.Title, StringComparison.Ordinal))
        {
            NotifyTitleChanged();
        }
    }

    protected override void OnLockChanged(bool locked) => State.IsLocked = locked;

    protected override void OnClosed(EventArgs e)
    {
        AudioDeviceService.Shared.DevicesChanged -= OnDevicesChanged;
        _changeTimer.Stop();
        base.OnClosed(e);
    }

    public void CaptureState()
    {
        CommitTitle();
        CopyPlacementTo(State.Placement);
        State.CornerRadius = WidgetCornerRadius;
    }

    /// <summary>Sets the timed auto-hide delay (minutes, 0 disables) and persists it.</summary>
    public void SetAutoHideMinutes(int minutes)
    {
        if (State.AutoHideMinutes == minutes)
        {
            return;
        }
        State.AutoHideMinutes = minutes;
        NotifyStateChanged();
    }

    /// <summary>
    /// The settings page edits the state's exclusion lists in place; this
    /// re-reads the live device lists and persists through the coordinator.
    /// </summary>
    public void RefreshAfterExternalEdit()
    {
        RefreshAudio();
        NotifyStateChanged();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => RequestHide();

    private void TitleEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && !_isSyncingTitle)
        {
            _changeTimer.Stop();
            _changeTimer.Start();
        }
    }

    private void CommitNow()
    {
        _changeTimer.Stop();
        CommitTitle();
        NotifyStateChanged();
    }

    private void CommitTitle() =>
        AudioSwitchService.CommitTitle(State, TitleEditor.Text, SameKindOtherTitles?.Invoke());

    // ------------------------------------------------------------------
    // Audio switching

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        // Endpoint notifications arrive on a COM thread.
        Dispatcher.BeginInvoke(RefreshAudio);
    }

    private void OutputButton_Click(object sender, RoutedEventArgs e) =>
        SwitchFlow(AudioDeviceService.EDataFlow.Render, State.ExcludedDeviceIds);

    private void InputButton_Click(object sender, RoutedEventArgs e) =>
        SwitchFlow(AudioDeviceService.EDataFlow.Capture, State.ExcludedInputDeviceIds);

    private void SwitchFlow(
        AudioDeviceService.EDataFlow flow, IReadOnlyCollection<string> excludedIds)
    {
        var service = AudioDeviceService.Shared;
        var devices = service.GetActiveDevices(flow);
        var next = AudioSwitchRules.Next(devices, excludedIds, service.GetDefaultDeviceId(flow));
        if (next is not null)
        {
            service.TrySetDefault(next.Id);
        }
        // The default-change notification refreshes the face as well;
        // refresh directly too so a failed notification never leaves
        // the card showing the device it just switched away from.
        RefreshAudio();
    }

    private void RefreshAudio()
    {
        RefreshRow(
            AudioDeviceService.EDataFlow.Render, State.ExcludedDeviceIds, isInput: false,
            OutputIcon, OutputNameText, OutputHintText);
        RefreshRow(
            AudioDeviceService.EDataFlow.Capture, State.ExcludedInputDeviceIds, isInput: true,
            InputIcon, InputNameText, InputHintText);
    }

    private static void RefreshRow(
        AudioDeviceService.EDataFlow flow,
        IReadOnlyCollection<string> excludedIds,
        bool isInput,
        TextBlock icon,
        TextBlock name,
        TextBlock hint)
    {
        var service = AudioDeviceService.Shared;
        var devices = service.GetActiveDevices(flow);
        var defaultId = service.GetDefaultDeviceId(flow);
        var current = devices.FirstOrDefault(
            device => string.Equals(device.Id, defaultId, StringComparison.Ordinal));
        var rotation = AudioSwitchRules.Rotation(devices, excludedIds);
        var fallbackKind = isInput
            ? AudioEndpointIconKind.Microphone
            : AudioEndpointIconKind.Speaker;

        if (devices.Count == 0)
        {
            icon.Text = GlyphFor(fallbackKind);
            name.Text = isInput ? "没有可用的输入设备" : "没有可用的输出设备";
            hint.Text = isInput ? "插上麦克风后会自动出现" : "插上音箱或耳机后会自动出现";
            return;
        }

        if (current is null)
        {
            icon.Text = GlyphFor(fallbackKind);
            name.Text = isInput ? "当前输入设备不可用" : "当前输出设备不可用";
            hint.Text = rotation.Count > 0
                ? $"点击切换到{rotation[0].Name}"
                : "轮换名单为空，在设置里恢复设备";
            return;
        }

        icon.Text = GlyphFor(isInput
            ? AudioSwitchRules.ClassifyInputIcon(current.Name)
            : AudioSwitchRules.ClassifyIcon(current.Name));
        name.Text = current.Name;
        var currentInRotation = rotation.Any(
            device => string.Equals(device.Id, current.Id, StringComparison.Ordinal));
        hint.Text = rotation.Count switch
        {
            0 => "轮换名单为空，在设置里恢复设备",
            1 when currentInRotation => "仅此设备在轮换中",
            1 => $"点击切换到{rotation[0].Name}",
            _ when !currentInRotation => $"当前设备不在轮换中 · 点击切换到{rotation[0].Name}",
            _ => $"点击切换 · 轮换中共 {rotation.Count} 个设备"
        };
    }

    private static string GlyphFor(AudioEndpointIconKind kind) => kind switch
    {
        AudioEndpointIconKind.Headphones => "\uE7F6",
        AudioEndpointIconKind.Headset => "\uE95B",
        AudioEndpointIconKind.Monitor => "\uE7F4",
        AudioEndpointIconKind.Bluetooth => "\uE702",
        AudioEndpointIconKind.Microphone => "\uE720",
        _ => "\uE767"
    };
}

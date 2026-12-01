using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Audio-switch card with two rows: the top row shows the computer's
/// current default output and cycles it through the active speakers and
/// headsets on click; the bottom row does the same for the default input
/// (microphone). Under each row sits a volume slider bound live to that
/// row's current default device. The device lists are never stored —
/// they are enumerated live from the system (and refreshed by endpoint
/// change notifications), so the same card works on any machine. The
/// only persisted device data is the owner's per-flow exclusion lists
/// plus the explicit opt-ins that override the built-in default rule
/// (digital pass-through endpoints stay out of the rotation unless the
/// owner turns them on — see AudioSwitchRules).
/// </summary>
public partial class AudioSwitchWidgetWindow : WidgetWindowBase
{
    private readonly DispatcherTimer _changeTimer;
    private readonly VolumeRow _outputVolumeRow;
    private readonly VolumeRow _inputVolumeRow;
    private bool _isSyncingTitle;

    public AudioSwitchWidgetWindow(AudioSwitchWidgetState state)
    {
        State = state;
        InitializeComponent();
        _outputVolumeRow = new VolumeRow(OutputVolumeSlider, OutputVolumeText);
        _inputVolumeRow = new VolumeRow(InputVolumeSlider, InputVolumeText);
        AttachDragTracking(_outputVolumeRow);
        AttachDragTracking(_inputVolumeRow);
        DataContext = state;
        ApplyAppearance(state.Appearance);
        ApplyPlacement(state.Placement, state.IsLocked);
        if (Height < 210)
        {
            // Cards seeded by earlier builds carry their shorter
            // heights; the input row and the two volume sliders need
            // the taller frame once. The grown height is what
            // CaptureState persists from here on.
            Height = 210;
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
            else
            {
                // Volume callbacks only live while the card is on
                // screen; hiding unregisters them (see RefreshVolumeRow
                // for the matching registration on the way back).
                DetachVolumeRows();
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
        DetachVolumeRows();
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
        SwitchFlow(AudioDeviceService.EDataFlow.Render);

    private void InputButton_Click(object sender, RoutedEventArgs e) =>
        SwitchFlow(AudioDeviceService.EDataFlow.Capture);

    private void SwitchFlow(AudioDeviceService.EDataFlow flow)
    {
        var service = AudioDeviceService.Shared;
        var devices = service.GetActiveDevices(flow);
        var next = AudioSwitchRules.Next(
            devices, EffectiveExcluded(flow, devices), service.GetDefaultDeviceId(flow));
        if (next is not null)
        {
            // Volume follows the owner across the switch, not the
            // device: read the outgoing default's level first and hand
            // it to the new default (RefreshVolumeRow applies the
            // carry when it rebinds), so neither the slider nor what
            // is heard jumps just because the endpoint changed. Each
            // flow carries only its own level. If the old level cannot
            // be read, nothing is carried and the new device simply
            // keeps its own volume.
            var row = flow == AudioDeviceService.EDataFlow.Render
                ? _outputVolumeRow
                : _inputVolumeRow;
            float? carry = null;
            if (row.Binding is not null
                && row.Binding.TryGetVolume(out var currentScalar))
            {
                carry = currentScalar;
            }
            if (service.TrySetDefault(next.Id) && carry is float carryScalar)
            {
                row.CarryVolume = carryScalar;
                row.CarryDeviceId = next.Id;
            }
        }
        // The default-change notification refreshes the face as well;
        // refresh directly too so a failed notification never leaves
        // the card showing the device it just switched away from.
        RefreshAudio();
    }

    /// <summary>
    /// The exclusion set one flow's rotation actually obeys: the owner's
    /// explicit exclusions with the built-in default rule (digital
    /// pass-through stays out unless explicitly opted in) folded in.
    /// </summary>
    private IReadOnlyCollection<string> EffectiveExcluded(
        AudioDeviceService.EDataFlow flow, IReadOnlyList<AudioEndpointInfo> devices) =>
        flow == AudioDeviceService.EDataFlow.Render
            ? AudioSwitchRules.EffectiveExcludedIds(
                devices, State.ExcludedDeviceIds, State.IncludedDeviceIds)
            : AudioSwitchRules.EffectiveExcludedIds(
                devices, State.ExcludedInputDeviceIds, State.IncludedInputDeviceIds);

    private void RefreshAudio()
    {
        var service = AudioDeviceService.Shared;
        var outputDevices = service.GetActiveDevices(AudioDeviceService.EDataFlow.Render);
        RefreshRow(
            outputDevices, EffectiveExcluded(AudioDeviceService.EDataFlow.Render, outputDevices),
            isInput: false, OutputIcon, OutputNameText, OutputHintText);
        var inputDevices = service.GetActiveDevices(AudioDeviceService.EDataFlow.Capture);
        RefreshRow(
            inputDevices, EffectiveExcluded(AudioDeviceService.EDataFlow.Capture, inputDevices),
            isInput: true, InputIcon, InputNameText, InputHintText);
        RefreshVolumeRows();
    }

    // ------------------------------------------------------------------
    // Volume sliders. Each slider is bound to the master volume of the
    // device its row currently shows as the default. Bindings (and
    // their IAudioEndpointVolume callbacks) only exist while the card
    // is visible: RefreshVolumeRow creates them on the way in and
    // DetachVolumeRow disposes them on hide/close, so no callback can
    // outlive the card or fire into it while it is away.

    private void RefreshVolumeRows()
    {
        RefreshVolumeRow(AudioDeviceService.EDataFlow.Render, _outputVolumeRow);
        RefreshVolumeRow(AudioDeviceService.EDataFlow.Capture, _inputVolumeRow);
    }

    private void RefreshVolumeRow(AudioDeviceService.EDataFlow flow, VolumeRow row)
    {
        if (!IsVisible)
        {
            DetachVolumeRow(row);
            return;
        }
        var service = AudioDeviceService.Shared;
        var defaultId = service.GetDefaultDeviceId(flow);
        if (defaultId is null)
        {
            DetachVolumeRow(row);
            SetVolumeUnavailable(row);
            return;
        }
        if (row.Binding is null
            || !string.Equals(row.DeviceId, defaultId, StringComparison.Ordinal))
        {
            // First bind, or the default device changed (row click,
            // system settings): follow the row to its new device.
            DetachVolumeRow(row);
            var deviceId = defaultId;
            row.Binding = service.TryCreateVolumeBinding(
                deviceId, scalar => OnExternalVolumeChanged(row, deviceId, scalar));
            row.DeviceId = row.Binding is null ? null : deviceId;
            if (row.Binding is null)
            {
                SetVolumeUnavailable(row);
                return;
            }
            // A rotation click may have carried the previous default's
            // volume over to this device: write it once, before the
            // read below, so the slider lands on the carried level
            // instead of this device's own. A carry addressed to a
            // different device is stale (the switch landed elsewhere)
            // and is dropped with the rebind.
            if (row.CarryVolume is float carryScalar
                && string.Equals(row.CarryDeviceId, deviceId, StringComparison.Ordinal))
            {
                row.Binding.TrySetVolume(carryScalar);
            }
            row.CarryVolume = null;
            row.CarryDeviceId = null;
        }
        if (row.Dragging)
        {
            return;
        }
        if (row.Binding.TryGetVolume(out var scalar))
        {
            ApplyVolume(row, scalar);
        }
        else
        {
            SetVolumeUnavailable(row);
        }
    }

    private void OnExternalVolumeChanged(VolumeRow row, string deviceId, float scalar)
    {
        // Raised on a COM callback thread whenever the endpoint's
        // volume changes anywhere (tray, top bar, another app — or the
        // echo of this card's own write).
        Dispatcher.BeginInvoke(() =>
        {
            if (row.Dragging
                || !string.Equals(row.DeviceId, deviceId, StringComparison.Ordinal))
            {
                return;
            }
            ApplyVolume(row, scalar);
        });
    }

    private void OutputVolumeSlider_ValueChanged(
        object sender, RoutedPropertyChangedEventArgs<double> e) =>
        OnVolumeSliderChanged(_outputVolumeRow);

    private void InputVolumeSlider_ValueChanged(
        object sender, RoutedPropertyChangedEventArgs<double> e) =>
        OnVolumeSliderChanged(_inputVolumeRow);

    private void OnVolumeSliderChanged(VolumeRow row)
    {
        if (row.Syncing)
        {
            // Programmatic sync (refresh or external change), not a
            // user drag: the endpoint already holds this value.
            return;
        }
        var percent = (int)Math.Round(row.Slider.Value);
        row.PercentText.Text = $"{percent}%";
        row.Binding?.TrySetVolume(percent / 100f);
    }

    private void ApplyVolume(VolumeRow row, float scalar)
    {
        var percent = (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100);
        row.Syncing = true;
        try
        {
            row.Slider.Value = percent;
            row.PercentText.Text = $"{percent}%";
            row.Slider.IsEnabled = true;
        }
        finally
        {
            row.Syncing = false;
        }
    }

    private void SetVolumeUnavailable(VolumeRow row)
    {
        row.Syncing = true;
        try
        {
            row.Slider.Value = 0;
            row.PercentText.Text = "--";
            row.Slider.IsEnabled = false;
        }
        finally
        {
            row.Syncing = false;
        }
    }

    private void DetachVolumeRows()
    {
        DetachVolumeRow(_outputVolumeRow);
        DetachVolumeRow(_inputVolumeRow);
    }

    private static void DetachVolumeRow(VolumeRow row)
    {
        row.Binding?.Dispose();
        row.Binding = null;
        row.DeviceId = null;
    }

    private static void AttachDragTracking(VolumeRow row)
    {
        // While the owner drags a slider, neither refreshes nor the
        // endpoint's change echo may move the thumb under their hand.
        row.Slider.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler((_, _) => row.Dragging = true));
        row.Slider.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) => row.Dragging = false));
    }

    private sealed class VolumeRow(Slider slider, TextBlock percentText)
    {
        public Slider Slider { get; } = slider;
        public TextBlock PercentText { get; } = percentText;
        public AudioDeviceService.IEndpointVolumeBinding? Binding;
        public string? DeviceId;
        public bool Syncing;
        public bool Dragging;
        public float? CarryVolume;
        public string? CarryDeviceId;
    }

    private static void RefreshRow(
        IReadOnlyList<AudioEndpointInfo> devices,
        IReadOnlyCollection<string> excludedIds,
        bool isInput,
        TextBlock icon,
        TextBlock name,
        TextBlock hint)
    {
        var service = AudioDeviceService.Shared;
        var defaultId = service.GetDefaultDeviceId(
            isInput ? AudioDeviceService.EDataFlow.Capture : AudioDeviceService.EDataFlow.Render);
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

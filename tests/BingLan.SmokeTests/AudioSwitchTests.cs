using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>音频切换卡：默认卡补建、轮换折算（排除/绕圈/不在名单）、图标分类与状态往返。</summary>
internal static class AudioSwitchTests
{
    internal static void RunAll()
    {
        TestEnsureDefaultCard();
        TestTitleRules();
        TestRotationAndNext();
        TestClassifyIcon();
        TestClassifyInputIcon();
        TestStateRoundTrip();
    }

    private static void TestEnsureDefaultCard()
    {
        var state = new AppState();
        Check(AudioSwitchService.EnsureDefaultCard(state) == 1,
            "an install without the card gains exactly one");
        Check(state.AudioSwitchWidgets.Count == 1,
            "the seeded card is in the list");
        Check(AudioSwitchService.EnsureDefaultCard(state) == 0
            && state.AudioSwitchWidgets.Count == 1,
            "seeding never duplicates the card");
        var card = state.AudioSwitchWidgets[0];
        Check(card.Title == WidgetTitleRules.DefaultAudioSwitchTitle,
            "the seeded card carries the default title");
        Check(!card.IsHidden && card.AutoHideMinutes == 0,
            "the seeded card starts shown and does not auto-hide");
        Check(card.ExcludedDeviceIds.Count == 0,
            "the seeded card excludes nothing");
        Check(card.ExcludedInputDeviceIds.Count == 0,
            "the seeded card excludes no input either");
    }

    private static void TestTitleRules()
    {
        var card = AudioSwitchService.CreateDefaultWidget();
        AudioSwitchService.CommitTitle(card, "  我的音箱  ");
        Check(card.Title == "我的音箱", "title commit trims whitespace");
        AudioSwitchService.CommitTitle(card, "");
        Check(card.Title == WidgetTitleRules.DefaultAudioSwitchTitle,
            "a blank title falls back to the default");
        AudioSwitchService.CommitTitle(card, "音频切换", ["音频切换"]);
        Check(card.Title == "音频切换 2", "a colliding title is deduplicated");
    }

    private static readonly AudioEndpointInfo Speaker = new("id-speaker", "扬声器 (Realtek)");
    private static readonly AudioEndpointInfo Headset = new("id-headset", "耳机 (USB Audio)");
    private static readonly AudioEndpointInfo Monitor = new("id-monitor", "DELL U2723 (HDMI)");

    private static void TestRotationAndNext()
    {
        var devices = new[] { Speaker, Headset, Monitor };

        var rotation = AudioSwitchRules.Rotation(devices, []);
        Check(rotation.Count == 3, "with no exclusions every device rotates");

        rotation = AudioSwitchRules.Rotation(devices, [Monitor.Id]);
        Check(rotation.Count == 2 && rotation[0] == Speaker && rotation[1] == Headset,
            "an excluded device leaves the rotation, order kept");

        Check(AudioSwitchRules.Next(devices, [], Speaker.Id) == Headset,
            "one click moves to the next device");
        Check(AudioSwitchRules.Next(devices, [], Monitor.Id) == Speaker,
            "the rotation wraps around to the first device");
        Check(AudioSwitchRules.Next(devices, [Monitor.Id], Headset.Id) == Speaker,
            "wrapping skips excluded devices");
        Check(AudioSwitchRules.Next(devices, [], "id-not-present") == Speaker,
            "an unknown current default restarts at the first device");
        Check(AudioSwitchRules.Next(devices, [Speaker.Id], Speaker.Id) == Headset,
            "a current default outside the rotation restarts at its first device");
        Check(AudioSwitchRules.Next([Speaker], [], Speaker.Id) is null,
            "a single-device rotation has nowhere to go");
        Check(AudioSwitchRules.Next([], [], null) is null,
            "no devices means no next device");
        Check(AudioSwitchRules.Next(devices, [Speaker.Id, Headset.Id, Monitor.Id], Speaker.Id) is null,
            "excluding everything leaves no next device");
    }

    private static void TestClassifyIcon()
    {
        Check(AudioSwitchRules.ClassifyIcon("扬声器 (Realtek(R) Audio)") == AudioEndpointIconKind.Speaker,
            "plain speakers classify as speakers");
        Check(AudioSwitchRules.ClassifyIcon("耳机 (USB Audio Device)") == AudioEndpointIconKind.Headphones,
            "headphones classify as headphones");
        Check(AudioSwitchRules.ClassifyIcon("Headphones (WH-1000XM5)") == AudioEndpointIconKind.Headphones,
            "english headphone names classify too");
        Check(AudioSwitchRules.ClassifyIcon("Hands-Free AG Audio (HUAWEI Eyewear 2)") == AudioEndpointIconKind.Headset,
            "hands-free endpoints classify as headsets");
        Check(AudioSwitchRules.ClassifyIcon("DELL U2723QX (NVIDIA High Definition Audio)") == AudioEndpointIconKind.Speaker,
            "a monitor without an HDMI marker stays a speaker");
        Check(AudioSwitchRules.ClassifyIcon("HDMI 输出 (AMD)") == AudioEndpointIconKind.Monitor,
            "an HDMI marker classifies as a monitor");
        Check(AudioSwitchRules.ClassifyIcon("蓝牙音箱 (Bluetooth)") == AudioEndpointIconKind.Bluetooth,
            "a bluetooth marker classifies as bluetooth");
        Check(AudioSwitchRules.ClassifyIcon(null) == AudioEndpointIconKind.Speaker,
            "a missing name falls back to speaker");
        Check(AudioSwitchRules.ClassifyIcon("") == AudioEndpointIconKind.Speaker,
            "an empty name falls back to speaker");
    }

    private static void TestClassifyInputIcon()
    {
        Check(AudioSwitchRules.ClassifyInputIcon("麦克风 (Realtek(R) Audio)") == AudioEndpointIconKind.Microphone,
            "a plain microphone classifies as a microphone");
        Check(AudioSwitchRules.ClassifyInputIcon("Microphone (USB Audio Device)") == AudioEndpointIconKind.Microphone,
            "english microphone names classify too");
        Check(AudioSwitchRules.ClassifyInputIcon("Hands-Free AG Audio (HUAWEI Eyewear 2)") == AudioEndpointIconKind.Headset,
            "a hands-free input classifies as a headset");
        Check(AudioSwitchRules.ClassifyInputIcon("耳机麦克风 (USB)") == AudioEndpointIconKind.Headphones,
            "a headset's input endpoint classifies as headphones");
        Check(AudioSwitchRules.ClassifyInputIcon(null) == AudioEndpointIconKind.Microphone,
            "a missing input name falls back to microphone");
        Check(AudioSwitchRules.ClassifyInputIcon("") == AudioEndpointIconKind.Microphone,
            "an empty input name falls back to microphone");

        // The input row rotates through the same pure rules as the output row.
        var mics = new[]
        {
            new AudioEndpointInfo("id-mic-a", "麦克风 A"),
            new AudioEndpointInfo("id-mic-b", "麦克风 B")
        };
        Check(AudioSwitchRules.Next(mics, [], "id-mic-a")?.Id == "id-mic-b",
            "one click on the input row moves to the next microphone");
        Check(AudioSwitchRules.Next(mics, [], "id-mic-b")?.Id == "id-mic-a",
            "the input rotation wraps around");
    }

    private static void TestStateRoundTrip()
    {
        var state = new AppState();
        AudioSwitchService.EnsureDefaultCard(state);
        state.AudioSwitchWidgets[0].ExcludedDeviceIds.Add("id-monitor");
        state.AudioSwitchWidgets[0].ExcludedInputDeviceIds.Add("id-mic-x");
        state.AudioSwitchWidgets[0].AutoHideMinutes = 30;

        var json = JsonSerializer.Serialize(state);
        var restored = JsonSerializer.Deserialize<AppState>(json);
        Check(restored is not null && restored.AudioSwitchWidgets.Count == 1,
            "the card survives a state round-trip");
        Check(restored!.AudioSwitchWidgets[0].ExcludedDeviceIds.SequenceEqual(["id-monitor"]),
            "exclusions survive the round-trip");
        Check(restored.AudioSwitchWidgets[0].ExcludedInputDeviceIds.SequenceEqual(["id-mic-x"]),
            "input exclusions survive the round-trip");
        Check(restored.AudioSwitchWidgets[0].AutoHideMinutes == 30,
            "the auto-hide delay survives the round-trip");
        Check(AppState.CurrentSchemaVersion == 77,
            "the schema version carries the audio-switch step");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("AudioSwitch check failed: " + message);
        }
    }
}

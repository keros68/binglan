using System.Text.Json;
using System.Text.Json.Serialization;
using BingLan.Core.Dock;

namespace BingLan.Core.Models;

public enum DockVisibilityMode
{
    ReserveWorkArea,
    SmartHide
}

/// <summary>How a hidden dock is brought back: the screen bottom edge, the handle, or both.</summary>
public enum DockRevealMode
{
    EdgeAndHandle,
    HandleOnly,
    EdgeOnly
}

public sealed class DockPinnedApp
{
    public string DisplayName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public string? AppUserModelId { get; set; }

    /// <summary>
    /// Path of a pinned folder, file or supported system place, or null for an app pin. Only the target is
    /// recorded; the item itself is never moved, copied or changed. Such pins never match
    /// running windows and are left out of shared themes.
    /// </summary>
    public string? TargetPath { get; set; }

    /// <summary>
    /// Command-line arguments of the source shortcut, verbatim, or null when the
    /// program needs none. Packaged apps (app model ID) never carry arguments.
    /// </summary>
    public string? Arguments { get; set; }

    /// <summary>
    /// Folder the shortcut starts the program in, or null to start in the program's
    /// own folder like Explorer does when opening an executable directly.
    /// </summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>
    /// File name of a custom icon in the app's icon folder, or null for the app's own
    /// icon. Only a bare generated name is kept, never a path.
    /// </summary>
    public string? IconFile { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class DockState
{
    public const double MinimumIconSize = 24d;
    public const double MaximumIconSize = 64d;
    public const double DefaultIconSize = 40d;
    public const double MaximumInnerPaddingDip = 12d;
    public const double MinimumBottomGapDip = 0d;
    public const double MaximumBottomGapDip = 64d;
    public const double DefaultBottomGapDip = DockLayoutMetrics.EdgeGapDip;
    public const double MinimumHoverMagnificationScale = 1.2d;
    public const double MaximumHoverMagnificationScale = 1.7d;
    public const double DefaultHoverMagnificationScale = 1.5d;
    public const string DefaultSurfaceColor = "#EAF5FC";
    public const double DefaultSurfaceOpacity = 0.84d;

    public bool IsEnabled { get; set; }
    /// <summary>
    /// Whether the fixed Windows Start menu entry appears at the left edge of the Dock.
    /// This is a machine-local preference and is never part of a shared theme.
    /// </summary>
    public bool ShowStartMenuButton { get; set; } = true;
    /// <summary>
    /// Whether the launcher entry appears in the Dock command group. Machine-local.
    /// </summary>
    public bool ShowLauncherButton { get; set; } = true;
    /// <summary>
    /// Whether the "show desktop" entry appears in the Dock command group. Machine-local.
    /// </summary>
    public bool ShowDesktopButton { get; set; } = true;
    /// <summary>Whether to show the Windows Task View button. Machine-local.</summary>
    public bool ShowTaskViewButton { get; set; }

    public bool ShowRecentWindowsButton { get; set; }
    /// <summary>Whether to show the Windows Quick Settings button. Machine-local.</summary>
    public bool ShowQuickSettingsButton { get; set; }
    /// <summary>Whether to show the BingLan control center button. Machine-local, off by default.</summary>
    public bool ShowControlCenterButton { get; set; }
    /// <summary>Place the control center at the left (top for a vertical Dock). Machine-local.</summary>
    public bool ControlCenterOnLeft { get; set; }
    /// <summary>Whether the music widget shows at the Dock's trailing end while something plays. Machine-local, off by default.</summary>
    public bool ShowMusicWidget { get; set; }
    /// <summary>Read from older settings only; loading turns it into <see cref="ShowClockWidget"/>.</summary>
    public bool ShowTrayClockWidget { get; set; }
    /// <summary>Whether time and date show at the Dock's trailing end. Machine-local, off by default.</summary>
    public bool ShowClockWidget { get; set; }
    public bool ShowClockSeconds { get; set; }
    /// <summary>Whether the weather widget (condition and temperature) shows. Machine-local, off by default.</summary>
    public bool ShowWeatherWidget { get; set; }
    /// <summary>Whether the date widget (a calendar page) shows. Machine-local, off by default.</summary>
    public bool ShowDateWidget { get; set; }
    /// <summary>Whether the CPU widget (a usage ring) shows. Machine-local, off by default.</summary>
    public bool ShowCpuWidget { get; set; }
    /// <summary>Whether the network speed widget (upload and download) shows. Machine-local, off by default.</summary>
    public bool ShowNetSpeedWidget { get; set; }
    /// <summary>
    /// Large tiles of the control center in order, or null for the defaults. Ids are the
    /// constants in <see cref="DockControlCenterRules"/>. Machine-local.
    /// </summary>
    public List<string>? ControlCenterLargeTiles { get; set; }
    /// <summary>Small buttons of the control center in order, or null for the defaults. Machine-local.</summary>
    public List<string>? ControlCenterSmallTiles { get; set; }
    /// <summary>Persistent physical display identity; null follows Windows primary.</summary>
    public string? MonitorKey { get; set; }
    /// <summary>Display name retained for compatibility with older configurations.</summary>
    public string? MonitorDeviceName { get; set; }
    /// <summary>Which monitor edge the dock sits on: Bottom (default), Left, or Right. Top is rejected.</summary>
    public DockEdge Edge { get; set; } = DockEdge.Bottom;
    public DockVisibilityMode VisibilityMode { get; set; } = DockVisibilityMode.ReserveWorkArea;
    public List<DockPinnedApp> PinnedApps { get; set; } = [];

    /// <summary>Show running pinned apps together with other running apps. Machine-local.</summary>
    public bool ShowRunningPinsSeparately { get; set; }

    /// <summary>
    /// Whether the Dock may start an on-demand elevated helper process (after user UAC
    /// consent) to restore, focus, or minimize administrator windows blocked by UIPI.
    /// Machine-local preference; never exported in shared themes. Off by default.
    /// </summary>
    public bool AllowElevatedWindowControl { get; set; }

    /// <summary>
    /// Apps whose running windows the dock leaves out, for windows that keep themselves
    /// off the Windows taskbar in ways the dock cannot detect.
    /// </summary>
    public List<DockPinnedApp> HiddenApps { get; set; } = [];

    /// <summary>Icon edge length in DIPs; the dock grows with it.</summary>
    public double IconSize { get; set; } = DefaultIconSize;

    /// <summary>
    /// Whether many open apps may shrink the icons below the chosen size so every app
    /// stays on the dock, down to the layout minimum; off keeps the chosen size and
    /// lets the row overflow into the scroll fallback.
    /// </summary>
    public bool AutoIconSize { get; set; } = true;

    /// <summary>Space between the button row and each long edge of the dock, in DIPs.</summary>
    public double InnerPaddingDip { get; set; } = DockLayoutMetrics.DefaultInnerPaddingDip;

    /// <summary>Total margin along the screen-edge axis, in DIPs.</summary>
    public double BottomGapDip { get; set; } = DefaultBottomGapDip;

    /// <summary>Keep all of a reserved bottom Dock's margin below the button surface.</summary>
    public bool FlushWithMaximizedWindows { get; set; }

    /// <summary>
    /// Whether hovering over a running Dock app shows a live window preview panel for
    /// picking among open windows. Machine-local preference; enabled by default.
    /// </summary>
    public bool HoverWindowPreview { get; set; } = true;

    /// <summary>
    /// Whether hovering over the dock applies macOS-style cosine-falloff magnification across
    /// nearby icons. Off by default; respects motion level and OS animation settings.
    /// </summary>
    public bool HoverMagnification { get; set; }

    /// <summary>Peak magnification factor (1.2–1.7, default 1.5) when hover magnification is on.</summary>
    public double HoverMagnificationScale { get; set; } = DefaultHoverMagnificationScale;

    /// <summary>
    /// Whether a reserved dock releases its work-area strip while a window is
    /// maximized on the dock's monitor, letting the window use the full height.
    /// </summary>
    public bool ReleaseWhenMaximized { get; set; }

    /// <summary>Include background maximized windows on the Dock's monitor when releasing reserved space.</summary>
    public bool ReleaseForBackgroundMaximizedWindow { get; set; } = true;

    /// <summary>
    /// Whether smart hide keeps the dock tucked away until the pointer reaches its edge
    /// or handle, instead of hiding it only while a window covers it. Off by default.
    /// </summary>
    public bool AutoHideAlways { get; set; }

    /// <summary>
    /// Whether a hidden dock shows itself for a few seconds when an app flashes for
    /// attention, so the mark is seen. Off by default: the mark stays on the app's icon
    /// and shows with the dock, and chat apps that flash often no longer pop it up.
    /// </summary>
    public bool RevealOnAttention { get; set; }

    /// <summary>
    /// Whether an app's dock icon bounces a few times when the app flashes for attention
    /// (a chat message). Off by default; follows the motion level and the system's
    /// animation switch, and a hidden dock pulses its handle instead.
    /// </summary>
    public bool BounceOnAttention { get; set; }

    public DockRevealMode RevealMode { get; set; } = DockRevealMode.EdgeAndHandle;

    /// <summary>
    /// Top-left of the hidden-dock handle in DIPs relative to the dock monitor, or
    /// null to keep the default corner until the user drags it.
    /// </summary>
    public double? HiddenHandleLeftDip { get; set; }

    public double? HiddenHandleTopDip { get; set; }

    /// <summary>Whether the dock takes its colours from the card material.</summary>
    public bool FollowCardLook { get; set; } = true;

    /// <summary>
    /// Whether the dock uses Windows 11 native Composition blur behind its tint.
    /// Turning it off renders a clean translucent WPF surface instead.
    /// </summary>
    public bool FrostedGlass { get; set; } = true;

    /// <summary>The dock's own colour, used when it does not follow the card material.</summary>
    public string SurfaceColor { get; set; } = DefaultSurfaceColor;

    private double _surfaceOpacity = DefaultSurfaceOpacity;

    /// <summary>
    /// The dock's own glass density when it does not follow the cards, presented with
    /// the same 5–96% range as the shared glass density.
    /// </summary>
    public double SurfaceOpacity
    {
        get => _surfaceOpacity;
        set => _surfaceOpacity = double.IsFinite(value)
            ? Math.Clamp(value, DesktopStyleRules.MinimumGlassDensity, DesktopStyleRules.MaximumGlassDensity)
            : DockState.DefaultSurfaceOpacity;
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

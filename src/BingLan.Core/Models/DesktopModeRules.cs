namespace BingLan.Core.Models;

public enum DesktopMode
{
    WindowsNative,
    IceBlueHybrid,
    AppleStyle
}

/// <summary>
/// The three desktop modes are presets over two independent settings, the ice-blue
/// dock and the native taskbar. Choosing a mode writes safe defaults to both; either
/// can still be changed on its own afterwards.
/// </summary>
public static class DesktopModeRules
{
    /// <summary>
    /// The three information cards whose data the top bar also carries; the apple mode
    /// hides them so the same facts do not show twice.
    /// </summary>
    public static readonly DesktopComponentKind[] TopBarInfoCardKinds =
    [
        DesktopComponentKind.TimeDate,
        DesktopComponentKind.Weather,
        DesktopComponentKind.Performance
    ];

    public static bool TopBarDuplicatesCard(TopBarModuleSwitches modules, DesktopComponentKind kind) => kind switch
    {
        DesktopComponentKind.TimeDate => TopBarRules.IsModuleOn(modules, TopBarModuleKind.Clock),
        DesktopComponentKind.Weather => TopBarRules.IsModuleOn(modules, TopBarModuleKind.Weather),
        DesktopComponentKind.Performance => TopBarRules.IsModuleOn(modules, TopBarModuleKind.Performance),
        DesktopComponentKind.PeripheralBattery => TopBarRules.IsModuleOn(modules, TopBarModuleKind.PeripheralBattery),
        _ => false
    };

    public static void SetCardVisibility(DesktopComponentState component, bool visible)
    {
        component.IsVisible = visible;
        if (component.Kind == DesktopComponentKind.PeripheralBattery || TopBarInfoCardKinds.Contains(component.Kind))
            component.ShowAlongsideTopBar = visible;
    }

    public static bool ShouldSuppressCard(TopBarModuleSwitches modules, DesktopComponentState component) =>
        !component.ShowAlongsideTopBar && TopBarDuplicatesCard(modules, component.Kind);

    public static void Apply(DesktopMode mode, DockState dock, TaskbarState taskbar)
    {
        ArgumentNullException.ThrowIfNull(dock);
        ArgumentNullException.ThrowIfNull(taskbar);

        switch (mode)
        {
            case DesktopMode.IceBlueHybrid:
                dock.IsEnabled = true;
                dock.VisibilityMode = DockVisibilityMode.ReserveWorkArea;
                dock.ReleaseWhenMaximized = false;
                taskbar.Mode = TaskbarMode.Transparent;
                taskbar.FullHide = false;
                break;
            case DesktopMode.AppleStyle:
                dock.IsEnabled = true;
                dock.VisibilityMode = DockVisibilityMode.ReserveWorkArea;
                dock.ReleaseWhenMaximized = false;
                taskbar.Mode = TaskbarMode.SmartHide;
                // Hidden while the app runs; the mode above is what returns when it is switched off.
                taskbar.FullHide = true;
                if (taskbar.EdgeRevealMode == TaskbarEdgeRevealMode.AnyEdge)
                {
                    taskbar.EdgeRevealMode = TaskbarEdgeRevealMode.CornersOnly;
                    taskbar.RevealOnlyAtCorners = true;
                }
                break;
            default:
                dock.IsEnabled = false;
                taskbar.Mode = TaskbarMode.SystemDefault;
                taskbar.FullHide = false;
                break;
        }
    }

    /// <summary>
    /// The full orchestration: the dock and taskbar defaults from the two-module Apply,
    /// plus the top bar and the information cards it replaces. The top bar never joins
    /// Detect: turning it on or off on its own is the same kind of drift as changing the
    /// taskbar mode, and the settings page shows it that way.
    /// </summary>
    public static void Apply(
        DesktopMode mode,
        DockState dock,
        TaskbarState taskbar,
        TopBarState topBar,
        DesktopExperienceState experience,
        bool updateInformationCards = true,
        bool supportsFullHide = true)
    {
        ArgumentNullException.ThrowIfNull(topBar);
        ArgumentNullException.ThrowIfNull(experience);

        Apply(mode, dock, taskbar);
        topBar.IsEnabled = mode == DesktopMode.AppleStyle;
        taskbar.FullHide &= supportsFullHide;
        if (taskbar.FullHide)
        {
            TopBarRules.SetModule(topBar, TopBarModuleKind.TrayOverflow, true);
        }
        if (mode == DesktopMode.AppleStyle && !TopBarRules.HasExplicitDisplayStyles(topBar))
        {
            TopBarRules.ApplyDensityPreset(topBar, TopBarDensityPreset.MacMinimal);
        }
        // The snow layout shows these cards on purpose, next to the top bar.
        if (updateInformationCards && experience.ActivePreset != DesktopLayoutPreset.Snow)
        {
            foreach (var kind in TopBarInfoCardKinds)
            {
                var component = experience.GetComponent(kind);
                component.IsVisible = mode != DesktopMode.AppleStyle;
                component.ShowAlongsideTopBar = false;
            }
        }
    }

    /// <summary>The mode matching the current settings, or null when they were customised.</summary>
    public static DesktopMode? Detect(DockState dock, TaskbarState taskbar)
    {
        ArgumentNullException.ThrowIfNull(dock);
        ArgumentNullException.ThrowIfNull(taskbar);

        return (dock.IsEnabled, taskbar.Mode) switch
        {
            (false, TaskbarMode.SystemDefault) => DesktopMode.WindowsNative,
            (true, TaskbarMode.Transparent or TaskbarMode.Blur) => DesktopMode.IceBlueHybrid,
            (true, TaskbarMode.SmartHide) => DesktopMode.AppleStyle,
            _ => null
        };
    }

    /// <summary>
    /// The mode the current settings start from, and what was changed on the Dock,
    /// taskbar or top bar pages since. The Dock and the top bar shape the desktop and
    /// weigh twice a taskbar style; the lowest weight wins, ties in the order ice-blue
    /// hybrid, apple, Windows native. Without a top bar state the top bar is not compared.
    /// </summary>
    public static DesktopModeMatch Match(DockState dock, TaskbarState taskbar, TopBarState? topBar)
    {
        ArgumentNullException.ThrowIfNull(dock);
        ArgumentNullException.ThrowIfNull(taskbar);

        DesktopModeMatch? best = null;
        var bestWeight = int.MaxValue;
        foreach (var mode in new[] { DesktopMode.IceBlueHybrid, DesktopMode.AppleStyle, DesktopMode.WindowsNative })
        {
            var differences = Differences(mode, dock, taskbar, topBar, out var weight, out var changed);
            if (weight < bestWeight)
            {
                best = new DesktopModeMatch(mode, differences)
                {
                    DockChanged = changed.Dock,
                    TaskbarChanged = changed.Taskbar,
                    TopBarChanged = changed.TopBar
                };
                bestWeight = weight;
            }
        }

        return best!;
    }

    private static List<string> Differences(
        DesktopMode mode,
        DockState dock,
        TaskbarState taskbar,
        TopBarState? topBar,
        out int weight,
        out (bool Dock, bool Taskbar, bool TopBar) changed)
    {
        var differences = new List<string>();
        weight = 0;
        changed = default;
        var dockOn = mode != DesktopMode.WindowsNative;
        if (dock.IsEnabled != dockOn)
        {
            differences.Add(dock.IsEnabled ? "开启了 Dock" : "关闭了 Dock");
            weight += 2;
            changed.Dock = true;
        }
        else if (dockOn)
        {
            if (dock.VisibilityMode == DockVisibilityMode.SmartHide)
            {
                differences.Add("Dock 改为智能隐藏");
                weight += 1;
                changed.Dock = true;
            }
            else if (dock.ReleaseWhenMaximized)
            {
                differences.Add("Dock 开启了最大化让出底部空间");
                weight += 1;
                changed.Dock = true;
            }
        }

        var taskbarMatches = mode switch
        {
            DesktopMode.IceBlueHybrid => taskbar.Mode is TaskbarMode.Transparent or TaskbarMode.Blur,
            DesktopMode.AppleStyle => taskbar.Mode == TaskbarMode.SmartHide,
            _ => taskbar.Mode == TaskbarMode.SystemDefault
        };
        if (!taskbarMatches)
        {
            differences.Add($"任务栏改为{GetTaskbarName(taskbar.Mode)}");
            weight += 1;
            changed.Taskbar = true;
        }
        else if (mode != DesktopMode.AppleStyle && taskbar.FullHide)
        {
            // An apple-style setup saved before full hiding existed keeps matching without it.
            differences.Add("任务栏改为完全隐藏");
            weight += 1;
            changed.Taskbar = true;
        }

        if (topBar is not null && topBar.IsEnabled != (mode == DesktopMode.AppleStyle))
        {
            differences.Add(topBar.IsEnabled ? "开启了顶部信息条" : "关闭了顶部信息条");
            weight += 2;
            changed.TopBar = true;
        }

        return differences;
    }

    public static string GetDockVisibilitySummary(DockState dock)
    {
        ArgumentNullException.ThrowIfNull(dock);
        if (!dock.IsEnabled)
        {
            return "已关闭";
        }

        if (dock.VisibilityMode == DockVisibilityMode.SmartHide)
        {
            return "智能隐藏";
        }

        return dock.ReleaseWhenMaximized
            ? "始终显示（最大化时让出底部空间）"
            : "始终显示，保留底部空间";
    }

    /// <summary>
    /// 在全局 Dock 设置页提示哪些屏单独设了与全局不同的显示方式；没有则返回 null。
    /// </summary>
    public static string? GetScreenDockVisibilityNote(
        DockVisibilityMode global,
        IEnumerable<(string Label, DockVisibilityMode? Mode)> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        var differing = screens
            .Where(screen => screen.Mode is { } mode && mode != global)
            .Select(screen => $"{screen.Label}单独设为“{(screen.Mode == DockVisibilityMode.SmartHide ? "智能隐藏" : "始终显示")}”")
            .ToList();
        return differing.Count == 0
            ? null
            : $"{string.Join("，", differing)}，不随这里变化；可在多屏设置中改为“跟随全局”。";
    }

    public static string GetTaskbarName(TaskbarMode mode) => mode switch
    {
        TaskbarMode.Transparent => "透明",
        TaskbarMode.Blur => "模糊",
        TaskbarMode.SmartHide => "自动隐藏",
        _ => "系统默认"
    };

    public static string GetName(DesktopMode mode) => mode switch
    {
        DesktopMode.IceBlueHybrid => "冰蓝混合",
        DesktopMode.AppleStyle => "苹果式",
        _ => "Windows 原生"
    };
}

/// <summary>A desktop mode and the settings changed away from it.</summary>
public sealed record DesktopModeMatch(DesktopMode Mode, IReadOnlyList<string> Differences)
{
    public bool IsExact => Differences.Count == 0;

    /// <summary>Whether the Dock, the taskbar or the top bar differs from the mode's defaults.</summary>
    public bool DockChanged { get; init; }

    public bool TaskbarChanged { get; init; }

    public bool TopBarChanged { get; init; }
}

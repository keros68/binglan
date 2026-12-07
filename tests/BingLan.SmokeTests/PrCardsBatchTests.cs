using System.Text.Json;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

/// <summary>
/// Regression tests for PR #71 (per-monitor spectrum suspension + opacity), PR #70 (width+height
/// fit-scale helper), and PR #68 (FileBox CompactTitle + group sharing + upward collapse height).
/// </summary>
public static class PrCardsBatchTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertNear(double expected, double actual, string message, double tolerance = 0.0001d)
    {
        if (!double.IsFinite(actual) || Math.Abs(expected - actual) > tolerance)
        {
            throw new InvalidOperationException($"{message}: 期望 {expected}，实际 {actual}");
        }
    }

    public static void Run()
    {
        TestSpectrumOpacityCoercionAndThemeRoundTrip();
        TestCalculateFitScaleAndWeatherReferenceWidth();
        TestCompactTitleGroupSharingAndUpwardCollapse();
        TestAudioSpectrumPerMonitorSuspensionRules();
    }

    private static void TestSpectrumOpacityCoercionAndThemeRoundTrip()
    {
        var component = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.AudioVisualizer);
        AssertNear(DesktopExperienceRules.DefaultSpectrumOpacity, component.SpectrumOpacity, "频谱不透明度默认应为 1.0");

        AssertNear(DesktopExperienceRules.MinimumSpectrumOpacity, DesktopExperienceRules.CoerceSpectrumOpacity(0d), "低于下限应夹到 0.15");
        AssertNear(DesktopExperienceRules.MinimumSpectrumOpacity, DesktopExperienceRules.CoerceSpectrumOpacity(-1d), "负值应夹到 0.15");
        AssertNear(DesktopExperienceRules.MaximumSpectrumOpacity, DesktopExperienceRules.CoerceSpectrumOpacity(1.5d), "高于上限应夹到 1.0");
        AssertNear(DesktopExperienceRules.DefaultSpectrumOpacity, DesktopExperienceRules.CoerceSpectrumOpacity(double.NaN), "NaN 应回退默认值");
        AssertNear(DesktopExperienceRules.DefaultSpectrumOpacity, DesktopExperienceRules.CoerceSpectrumOpacity(double.PositiveInfinity), "正无穷应回退默认值");
        AssertNear(DesktopExperienceRules.DefaultSpectrumOpacity, DesktopExperienceRules.CoerceSpectrumOpacity(double.NegativeInfinity), "负无穷应回退默认值");
        AssertNear(0.42d, DesktopExperienceRules.CoerceSpectrumOpacity(0.42d), "合法不透明度应原样保留");

        component.SpectrumOpacity = 0.05d;
        AssertNear(DesktopExperienceRules.MinimumSpectrumOpacity, component.SpectrumOpacity, "属性写入过小值应被夹取");
        component.SpectrumOpacity = 0.63d;
        AssertNear(0.63d, component.SpectrumOpacity, "属性写入合法值应生效");

        // Legacy JSON missing SpectrumOpacity must preserve the 1.0 default.
        var legacy = JsonSerializer.Deserialize<DesktopComponentState>("""{"Kind":5,"IsVisible":true}""")!;
        AssertNear(DesktopExperienceRules.DefaultSpectrumOpacity, legacy.SpectrumOpacity, "旧存档缺少 SpectrumOpacity 时应默认 1.0");

        // Export -> Serialize -> Deserialize -> Normalize -> ApplyVisuals round-trip.
        var state = new AppState();
        DesktopExperienceRules.Normalize(state.DesktopExperience);
        state.DesktopExperience.GetComponent(DesktopComponentKind.AudioVisualizer).SpectrumOpacity = 0.42d;

        var area = new ThemeArea(0d, 0d, 1920d, 1080d);
        var exported = ThemeRules.Export(state, "频谱测试主题", area, new Version(0, 2, 0));
        var exportedToken = exported.Tokens.Components.First(c => c.Kind == DesktopComponentKind.AudioVisualizer);
        AssertNear(0.42d, exportedToken.SpectrumOpacity, "主题导出应包含频谱不透明度");

        var roundTripped = JsonSerializer.Deserialize<ThemePackage>(JsonSerializer.Serialize(exported))!;
        ThemeRules.Normalize(roundTripped);
        var targetExperience = DesktopExperienceRules.CreateDefault();
        ThemeRules.ApplyVisuals(roundTripped, targetExperience, area);
        AssertNear(
            0.42d,
            targetExperience.GetComponent(DesktopComponentKind.AudioVisualizer).SpectrumOpacity,
            "主题往返应用应还原频谱不透明度");

        // Theme normalize must clamp out-of-range values imported from external packages.
        var token = roundTripped.Tokens.Components.First(c => c.Kind == DesktopComponentKind.AudioVisualizer);
        token.SpectrumOpacity = 0.01d;
        ThemeRules.Normalize(roundTripped);
        AssertNear(DesktopExperienceRules.MinimumSpectrumOpacity, token.SpectrumOpacity, "主题规范化应夹住过小不透明度");

        token.SpectrumOpacity = 2.5d;
        ThemeRules.Normalize(roundTripped);
        AssertNear(DesktopExperienceRules.MaximumSpectrumOpacity, token.SpectrumOpacity, "主题规范化应夹住过大不透明度");

        token.SpectrumOpacity = double.NaN;
        ThemeRules.Normalize(roundTripped);
        AssertNear(DesktopExperienceRules.DefaultSpectrumOpacity, token.SpectrumOpacity, "主题规范化应把 NaN 回退为默认 1.0");
    }

    private static void TestCalculateFitScaleAndWeatherReferenceWidth()
    {
        // Proportional 2x growth.
        AssertNear(
            2.0d,
            DesktopExperienceRules.CalculateFitScale(560d, 280d, 274d, 137d, 0.85d, 3d),
            "等比 2 倍窗口应返回 2.0");

        // Tall-and-narrow window: height ratio is ~2.92 but width ratio is ~0.786 -> must be width-bound and clamped to minScale.
        AssertNear(
            0.85d,
            DesktopExperienceRules.CalculateFitScale(220d, 280d, 400d, 137d, 0.85d, 3d),
            "窄高窗口必须受宽度约束且夹到下限 0.85，不得横向裁切");

        // Moderately narrow-and-tall window: width ratio 1.1 < height ratio 2.92 -> takes 1.1.
        AssertNear(
            1.1d,
            DesktopExperienceRules.CalculateFitScale(308d, 280d, 400d, 137d, 0.85d, 3d),
            "高而略宽窗口应取较小的宽度比 1.1");

        // Wide-and-short window: width ratio 2.5 > height ratio 1.0 -> takes 1.0.
        AssertNear(
            1.0d,
            DesktopExperienceRules.CalculateFitScale(700d, 280d, 137d, 137d, 0.85d, 3d),
            "宽矮窗口应受高度约束取 1.0");

        // Upper clamp bound.
        AssertNear(
            3.0d,
            DesktopExperienceRules.CalculateFitScale(1400d, 280d, 700d, 137d, 0.85d, 3d),
            "超大窗口应夹到上限 3.0");

        // Custom clamp bounds for reuse by other cards (e.g. peripheral battery).
        AssertNear(
            2.0d,
            DesktopExperienceRules.CalculateFitScale(900d, 300d, 600d, 200d, 0.7d, 2.0d),
            "自定义上限应生效");
        AssertNear(
            0.7d,
            DesktopExperienceRules.CalculateFitScale(150d, 300d, 100d, 200d, 0.7d, 2.0d),
            "自定义下限应生效");

        // Invalid dimensions fall back to 1.0 clamped to [minScale, maxScale].
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(0d, 280d, 200d, 137d, 0.85d, 3d), "availableWidth=0 应安全回退");
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(-50d, 280d, 200d, 137d, 0.85d, 3d), "负宽度应安全回退");
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(280d, 0d, 200d, 137d, 0.85d, 3d), "referenceWidth=0 应安全回退");
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(280d, 280d, double.NaN, 137d, 0.85d, 3d), "NaN 高度应安全回退");
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(double.PositiveInfinity, 280d, 200d, 137d, 0.85d, 3d), "无穷大宽度应安全回退");
        AssertNear(1.2d, DesktopExperienceRules.CalculateFitScale(double.NaN, 280d, 200d, 137d, 1.2d, 2.0d), "无效输入回退 1.0 时应夹入 [1.2, 2.0]");
        AssertNear(0.8d, DesktopExperienceRules.CalculateFitScale(double.NaN, 280d, 200d, 137d, 0.5d, 0.8d), "无效输入回退 1.0 时应夹入 [0.5, 0.8]");

        // Invalid scale bounds fall back to 1.0.
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(400d, 280d, 300d, 137d, 2.0d, 1.0d), "minScale > maxScale 应返回 1.0");
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(400d, 280d, 300d, 137d, 0d, 3.0d), "minScale <= 0 应返回 1.0");
        AssertNear(1.0d, DesktopExperienceRules.CalculateFitScale(400d, 280d, 300d, 137d, double.NaN, 3.0d), "NaN 下限应返回 1.0");

        // Weather reference width and fixed horizontal chrome scale properly with fontScale and density.
        var compactChrome = DesktopExperienceRules.GetWeatherHorizontalChromeWidth(DesktopInformationDensity.Compact);
        var standardChrome = DesktopExperienceRules.GetWeatherHorizontalChromeWidth(DesktopInformationDensity.Standard);
        var comfortableChrome = DesktopExperienceRules.GetWeatherHorizontalChromeWidth(DesktopInformationDensity.Comfortable);
        AssertNear(38d, compactChrome, "紧凑档位水平固定边距+内边距应为 38 DIP");
        AssertNear(44d, standardChrome, "标准档位水平固定边距+内边距应为 44 DIP");
        AssertNear(48d, comfortableChrome, "宽松档位水平固定边距+内边距应为 48 DIP");
        var compactWidth = DesktopExperienceRules.CalculateWeatherMinWidth(1.0d, DesktopInformationDensity.Compact);
        var standardWidth = DesktopExperienceRules.CalculateWeatherMinWidth(1.0d, DesktopInformationDensity.Standard);
        var comfortableWidth = DesktopExperienceRules.CalculateWeatherMinWidth(1.0d, DesktopInformationDensity.Comfortable);
        var scaledWidth = DesktopExperienceRules.CalculateWeatherMinWidth(1.5d, DesktopInformationDensity.Standard);
        Assert(compactWidth < standardWidth && standardWidth < comfortableWidth, "天气参考宽度应随疏密档位递增");
        Assert(scaledWidth > standardWidth, "天气参考宽度应随字号缩放递增");
        var refContentWidth = standardWidth - standardChrome;
        var defaultContentFit = DesktopExperienceRules.CalculateFitScale(320d - standardChrome, refContentWidth, 137d, 137d, 0.85d, 3d);
        AssertNear(1.0d, defaultContentFit, "默认尺寸天气卡扣去水平固定留白后缩放仍应为 1.0");
        var narrowContentFit = DesktopExperienceRules.CalculateFitScale(250d - standardChrome, refContentWidth, 300d, 137d, 0.85d, 3d);
        Assert(narrowContentFit < 250d / standardWidth && narrowContentFit > 0.85d, "窄窗口按净内容宽度计算缩放应比外框直接比更早缩小以减轻裁切");
    }

    private static void TestCompactTitleGroupSharingAndUpwardCollapse()
    {
        var fresh = new FileBoxState();
        Assert(!fresh.CompactTitle, "新建文件收纳盒默认不开启紧凑标题");

        var legacy = JsonSerializer.Deserialize<FileBoxState>("""{"Title":"旧收纳盒"}""")!;
        Assert(!legacy.CompactTitle, "旧存档缺 CompactTitle 字段时应默认关闭");

        // NormalizeGroups syncs CompactTitle from the active tab across all siblings while keeping per-tab fields intact.
        var groupId = Guid.NewGuid();
        var activeTab = new FileBoxState
        {
            Title = "文档",
            GroupId = groupId,
            TabOrder = 0,
            IsActiveTab = true,
            CompactTitle = true,
            ViewMode = FileBoxViewMode.List
        };
        var inactiveTab = new FileBoxState
        {
            Title = "图片",
            GroupId = groupId,
            TabOrder = 1,
            IsActiveTab = false,
            CompactTitle = false,
            ViewMode = FileBoxViewMode.Tiles
        };
        FileBoxGroupRules.NormalizeGroups([activeTab, inactiveTab]);
        Assert(activeTab.CompactTitle && inactiveTab.CompactTitle, "NormalizeGroups 应将活动页的 CompactTitle 同步到同组全部标签页");
        Assert(inactiveTab.ViewMode == FileBoxViewMode.Tiles && inactiveTab.Title == "图片", "同步组共享属性不应覆盖逐页标题或视图模式");

        // Toggling CompactTitle off on the active tab syncs to all members.
        activeTab.CompactTitle = false;
        FileBoxGroupRules.SyncGroupSharedProperties(activeTab, [activeTab, inactiveTab]);
        Assert(!inactiveTab.CompactTitle, "SyncGroupSharedProperties 应将关闭状态同步到同组标签页");

        // Merging a standalone box into a compact-title host adopts the host's CompactTitle.
        var targetHost = new FileBoxState { Title = "宿主", CompactTitle = true };
        var incoming = new FileBoxState { Title = "新页", CompactTitle = false };
        FileBoxGroupRules.Merge([incoming], [targetHost]);
        Assert(incoming.CompactTitle && targetHost.CompactTitle, "合并进紧凑标题宿主后，新标签页应继承紧凑标题");

        // Detaching preserves CompactTitle on remaining members.
        var third = new FileBoxState { Title = "第三页", CompactTitle = false };
        FileBoxGroupRules.Merge([third], [targetHost, incoming]);
        var remaining = FileBoxGroupRules.Detach(third, [targetHost, incoming, third]);
        Assert(remaining.All(member => member.CompactTitle), "拆出标签页后剩余组成员应保持紧凑标题一致");

        // Upward collapsed geometry respects compact (40 DIP) vs standard (48 DIP) title bar heights at 225% DPI.
        var expanded = new PixelRect(100, 200, 500, 600);
        var standardCollapsed = FileBoxExpansionRules.ResolveUpwardCollapsedBounds(expanded, dpiScaleY: 2.25d, collapsedHeightDip: 48d);
        var compactCollapsed = FileBoxExpansionRules.ResolveUpwardCollapsedBounds(expanded, dpiScaleY: 2.25d, collapsedHeightDip: 40d);
        Assert(standardCollapsed.Bottom == expanded.Bottom && standardCollapsed.Height == 108, "225% DPI 下标准标题条向上折叠高度应为 108 px 并保持底边不动");
        Assert(compactCollapsed.Bottom == expanded.Bottom && compactCollapsed.Height == 90, "225% DPI 下紧凑标题条向上折叠高度应为 90 px 并保持底边不动");
    }

    private static void TestAudioSpectrumPerMonitorSuspensionRules()
    {
        const nint monitorA = 1001;
        const nint monitorB = 2002;

        // 1. Manual game mode suspends globally regardless of monitor.
        Assert(
            DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: true,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: monitorA,
                opaqueOccludedMonitorHandle: 0),
            "手动游戏模式应全局暂停频谱");
        Assert(
            DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: true,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: 0,
                opaqueOccludedMonitorHandle: 0),
            "手动游戏模式在窗口句柄尚未建立时也应暂停频谱");

        // 2. Opaque true full-screen foreground app suspends globally to protect frame pacing.
        Assert(
            DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: true,
                spectrumMonitorHandle: monitorA,
                opaqueOccludedMonitorHandle: monitorB),
            "前台不透明真全屏应用应全局暂停频谱以保护帧率");

        // 3. Opaque maximized window on Monitor B must NOT suspend spectrum on Monitor A.
        Assert(
            !DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: monitorA,
                opaqueOccludedMonitorHandle: monitorB),
            "副屏最大化窗口不得暂停主屏频谱");

        // 4. Opaque maximized window covering Monitor A MUST suspend spectrum on Monitor A.
        Assert(
            DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: monitorA,
                opaqueOccludedMonitorHandle: monitorA),
            "同屏不透明最大化全覆盖窗口应暂停该屏频谱以节省采样与渲染");

        // 5. Transparent / non-occluding window on Monitor A (opaqueOccludedMonitorHandle == 0) must NOT suspend.
        Assert(
            !DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: monitorA,
                opaqueOccludedMonitorHandle: 0),
            "透明或非遮挡窗口覆盖同屏时不应暂停频谱");

        // 6. Visible borderless full-screen surface on Monitor A while foreground is on Monitor B suspends only Monitor A.
        Assert(
            DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: monitorA,
                opaqueOccludedMonitorHandle: 0,
                monitorHasVisibleFullScreen: true),
            "本屏存在可见无边框全屏表面时应暂停本屏频谱");
        Assert(
            !DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: monitorB,
                opaqueOccludedMonitorHandle: 0,
                monitorHasVisibleFullScreen: false),
            "其他屏无全屏表面时不应被误暂停");

        // 7. Zero monitor handle (before HWND creation) must not falsely suspend on another monitor's maximized window.
        Assert(
            !DesktopExperienceRules.ShouldSuspendAudioSpectrum(
                gameModeActive: false,
                opaqueTrueFullScreenInFront: false,
                spectrumMonitorHandle: 0,
                opaqueOccludedMonitorHandle: monitorB),
            "句柄尚未就绪时不应被非真全屏最大化窗口误暂停");

        // 7b. Foreground opaque true full-screen resolution: unmaximized transparent/layered overlays
        //     must NEVER trigger global or per-monitor spectrum suspension, while opaque games and
        //     transient dialogs over an F11/game window keep spectrum suspended.
        var transparentOverlayState = DesktopExperienceRules.ResolveForegroundOpaqueFullScreenState(
            directFullScreen: true,
            directTrueFullScreen: true,
            gameLikeFullScreen: false,
            foregroundIsOpaque: false);
        Assert(!transparentOverlayState.OpaqueTrueFullScreen && !transparentOverlayState.OpaqueMonitorOccluded,
            "未最大化全屏透明/工具覆盖层不得全局或同屏暂停频谱");
        var translucentLayeredOverlayState = DesktopExperienceRules.ResolveForegroundOpaqueFullScreenState(
            directFullScreen: true,
            directTrueFullScreen: true,
            gameLikeFullScreen: true,
            foregroundIsOpaque: false);
        Assert(!translucentLayeredOverlayState.OpaqueTrueFullScreen && !translucentLayeredOverlayState.OpaqueMonitorOccluded,
            "未最大化全屏半透明分层覆盖层（如录屏/截图遮罩）不得全局或同屏暂停频谱");
        var opaqueGameState = DesktopExperienceRules.ResolveForegroundOpaqueFullScreenState(
            directFullScreen: true,
            directTrueFullScreen: true,
            gameLikeFullScreen: true,
            foregroundIsOpaque: true);
        Assert(opaqueGameState.OpaqueTrueFullScreen && opaqueGameState.OpaqueMonitorOccluded,
            "不透明真全屏游戏或视频应同时触发全局与本屏暂停");
        var transientOverF11State = DesktopExperienceRules.ResolveForegroundOpaqueFullScreenState(
            directFullScreen: false,
            directTrueFullScreen: false,
            gameLikeFullScreen: true,
            foregroundIsOpaque: false);
        Assert(transientOverF11State.OpaqueTrueFullScreen && transientOverF11State.OpaqueMonitorOccluded,
            "全屏游戏或 F11 浏览器上的瞬态弹窗/另存为对话框仍应保持频谱暂停");
        var opaqueMaximizedState = DesktopExperienceRules.ResolveForegroundOpaqueFullScreenState(
            directFullScreen: true,
            directTrueFullScreen: false,
            gameLikeFullScreen: false,
            foregroundIsOpaque: true);
        Assert(!opaqueMaximizedState.OpaqueTrueFullScreen && opaqueMaximizedState.OpaqueMonitorOccluded,
            "隐藏任务栏下的不透明最大化窗口仅应标记本屏遮挡，不得全局暂停其他屏频谱");

        // 8. Opaque occluding window style classification.
        Assert(
            DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: false,
                isToolOrTransparent: false,
                isLayered: false,
                hasLayeredAttributes: false,
                usesColorKey: false,
                usesAlpha: false,
                layeredAlpha: 0),
            "普通可见非分层窗口应判定为不透明遮挡");
        Assert(
            !DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: false,
                isCloaked: false,
                isToolOrTransparent: false,
                isLayered: false,
                hasLayeredAttributes: false,
                usesColorKey: false,
                usesAlpha: false,
                layeredAlpha: 255),
            "不可见窗口不应判定为遮挡");
        Assert(
            !DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: true,
                isToolOrTransparent: false,
                isLayered: false,
                hasLayeredAttributes: false,
                usesColorKey: false,
                usesAlpha: false,
                layeredAlpha: 255),
            "DWM 隐藏(Cloaked)窗口不应判定为遮挡");
        Assert(
            !DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: false,
                isToolOrTransparent: true,
                isLayered: false,
                hasLayeredAttributes: false,
                usesColorKey: false,
                usesAlpha: false,
                layeredAlpha: 255),
            "工具窗或点击穿透覆盖层不应判定为不透明遮挡");
        Assert(
            DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: false,
                isToolOrTransparent: false,
                isLayered: true,
                hasLayeredAttributes: true,
                usesColorKey: false,
                usesAlpha: true,
                layeredAlpha: 255),
            "Alpha=255 且无色键的分层窗口应判定为不透明遮挡");
        Assert(
            !DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: false,
                isToolOrTransparent: false,
                isLayered: true,
                hasLayeredAttributes: true,
                usesColorKey: false,
                usesAlpha: true,
                layeredAlpha: 200),
            "半透明分层窗口不应判定为不透明遮挡");
        Assert(
            !DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: false,
                isToolOrTransparent: false,
                isLayered: true,
                hasLayeredAttributes: true,
                usesColorKey: true,
                usesAlpha: true,
                layeredAlpha: 255),
            "色键镂空分层窗口不应判定为不透明遮挡");
        Assert(
            !DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
                isVisible: true,
                isCloaked: false,
                isToolOrTransparent: false,
                isLayered: true,
                hasLayeredAttributes: false,
                usesColorKey: false,
                usesAlpha: false,
                layeredAlpha: 255),
            "逐像素 UpdateLayeredWindow 分层窗口不保证不透明，不应判定为不透明遮挡");
    }
}

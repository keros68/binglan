using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

namespace BingLan.SmokeTests;

internal static class ResidentLauncherTests
{
    public static void RunAll()
    {
        TestDefaultsStayOff();
        TestUpgradeKeepsCardOffOnEveryScreen();
        TestPreferencesNormalizeAndRoundTrip();
        TestThemeExportLeavesOutResidentPreferences();
        TestIconCrop();
    }

    private static void TestDefaultsStayOff()
    {
        var fresh = LocalStateStore.CreateDefault();
        var component = fresh.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher);
        Check(!component.IsVisible, "新状态的常驻总览卡必须默认关闭");
        Check(component.Placement.Width == DesktopExperienceRules.DefaultResidentLauncherWidth
            && component.Placement.Height == DesktopExperienceRules.DefaultResidentLauncherHeight,
            "常驻总览卡默认尺寸应为 760×470");
        var look = DesktopStyleRules.ComponentLook(DesktopComponentKind.ResidentLauncher, new DesktopStyleState(), 0.18d);
        Check(Math.Abs(component.Appearance.BackgroundOpacity - 0.06d) < 0.001 && component.CornerRadius == 22d
            && component.Appearance.TextColor == look.TextColor,
            "常驻总览卡默认应为接近透明的底板、22 圆角与裸文字颜色");
        var clear = new DesktopStyleState { Glass = GlassMode.Clear };
        var dark = new DesktopStyleState { Glass = GlassMode.Dark };
        Check(DesktopStyleRules.ComponentLook(DesktopComponentKind.ResidentLauncher, clear, 0.18d).BackgroundOpacity == 0.06d
            && DesktopStyleRules.ComponentLook(DesktopComponentKind.ResidentLauncher, dark, 0.18d).BackgroundOpacity == 0.06d,
            "切换全局材质时常驻总览卡仍保持接近透明的底板");
        Check(DesktopExperienceRules.ComponentOrder.Contains(DesktopComponentKind.ResidentLauncher),
            "常驻总览卡应出现在组件顺序中");
        Check(DesktopExperienceRules.GetComponentName(DesktopComponentKind.ResidentLauncher) == "常驻总览卡",
            "常驻总览卡应有中文名称");
        var resident = LocalStateStore.CreateDefault();
        foreach (var other in resident.DesktopExperience.Components) other.IsVisible = false;
        resident.InformationWidgets.Clear();
        resident.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = true;
        Check(LegacyRootNoticeRules.HasVisibleRootCards(resident), "开启的常驻总览卡应被算作主屏可见卡片");
    }

    private static void TestUpgradeKeepsCardOffOnEveryScreen()
    {
        Check(AppState.CurrentSchemaVersion >= 79, "SchemaVersion 应递增至至少 79");
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-Resident-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var store = new LocalStateStore(tempDir);
            // A stray visible flag in a v78 file must not survive the upgrade on any screen.
            File.WriteAllText(store.StatePath, """
                {
                  "SchemaVersion": 78,
                  "DesktopExperience": {
                    "ActivePreset": 0,
                    "Components": [ { "Kind": 0, "IsVisible": true }, { "Kind": 9, "IsVisible": true } ]
                  },
                  "MultiScreen": {
                    "Enabled": true,
                    "RootMonitorKey": "MONITOR-PRIMARY",
                    "Screens": {
                      "MONITOR-SEC": {
                        "MonitorKey": "MONITOR-SEC",
                        "Experience": { "ActivePreset": 0, "Components": [ { "Kind": 9, "IsVisible": true } ] }
                      }
                    }
                  }
                }
                """);
            var migrated = store.Load();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "v78 配置应迁移到当前版本");
            Check(!migrated.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible,
                "升级后主屏常驻总览卡必须保持关闭");
            Check(!migrated.MultiScreen!.Screens["MONITOR-SEC"].Experience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible,
                "升级后副屏常驻总览卡必须保持关闭");
            Check(migrated.DesktopExperience.GetComponent(DesktopComponentKind.TimeDate).IsVisible,
                "升级不应改动其他卡片");

            migrated.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = true;
            store.Save(migrated);
            var reloaded = new LocalStateStore(tempDir).Load();
            Check(reloaded.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible,
                "用户开启的常驻总览卡重启后应保留");
            var withCard = LocalStateStore.DescribeBackup(store.StatePath);
            reloaded.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = false;
            store.Save(reloaded);
            var withoutCard = LocalStateStore.DescribeBackup(store.StatePath);
            Check(withCard is not null && withoutCard is not null && withCard.CardCount == withoutCard.CardCount + 1,
                "备份摘要应把开启的常驻总览卡计入卡片数");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestPreferencesNormalizeAndRoundTrip()
    {
        var fresh = new LauncherPreferencesState();
        var r = fresh.Resident;
        Check(r.IconSize == 64 && r.GapX == 22 && r.GapY == 18 && r.LabelSize == 12
            && r.LabelMode == ResidentLabelMode.SingleLine && r.ChromeMode == ResidentChromeMode.OnHover
            && r.HighResolutionIcons && r.NormalizeIcons && r.SelectedGroup is null,
            "常驻总览卡默认值应与确认的样式稿一致");

        var broken = new LauncherPreferencesState { Resident = null! };
        broken.Normalize();
        Check(broken.Resident is not null, "常驻设置缺失时应补回默认值");

        var wild = new LauncherPreferencesState
        {
            Resident = new LauncherResidentPreferences
            {
                IconSize = 400, GapX = -3, GapY = double.NaN, LabelSize = 2,
                LabelMode = (ResidentLabelMode)9, ChromeMode = (ResidentChromeMode)9,
                SelectedGroup = "   "
            }
        };
        wild.Normalize();
        Check(wild.Resident.IconSize == LauncherResidentPreferences.MaxIconSize && wild.Resident.GapX == 0
            && wild.Resident.GapY == LauncherResidentPreferences.DefaultGapY
            && wild.Resident.LabelSize == LauncherResidentPreferences.MinLabelSize
            && wild.Resident.LabelMode == ResidentLabelMode.SingleLine
            && wild.Resident.ChromeMode == ResidentChromeMode.OnHover
            && wild.Resident.SelectedGroup is null,
            "越界的常驻设置应收拢到有效范围");

        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-ResidentPrefs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LocalStateStore(tempDir);
            var state = LocalStateStore.CreateDefault();
            state.LauncherPreferences.Resident.IconSize = 80;
            state.LauncherPreferences.Resident.LabelMode = ResidentLabelMode.Hidden;
            state.LauncherPreferences.Resident.HighResolutionIcons = false;
            state.LauncherPreferences.Resident.SelectedGroup = "cat:Office";
            store.Save(state);
            var loaded = new LocalStateStore(tempDir).Load().LauncherPreferences.Resident;
            Check(loaded.IconSize == 80 && loaded.LabelMode == ResidentLabelMode.Hidden
                && !loaded.HighResolutionIcons && loaded.SelectedGroup == "cat:Office",
                "常驻设置保存后应原样读回");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestThemeExportLeavesOutResidentPreferences()
    {
        var state = LocalStateStore.CreateDefault();
        state.LauncherPreferences.Resident.SelectedGroup = "group:SecretGroupId";
        state.LauncherPreferences.Resident.IconSize = 88;
        state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = true;
        var package = ThemeRules.Export(state, "ResidentPrivacy", new ThemeArea(0, 0, 1920, 1080), new Version(1, 0, 1));
        var json = JsonSerializer.Serialize(package);
        foreach (var token in new[] { "SecretGroupId", "HighResolutionIcons", "NormalizeIcons", "SelectedGroup" })
        {
            Check(!json.Contains(token, StringComparison.OrdinalIgnoreCase), $"主题导出不得包含常驻总览卡本机设置：{token}");
        }
    }

    private static void TestIconCrop()
    {
        const int size = 16, stride = size * 4;
        Check(IconNormalizationRules.FindSquareCrop(new byte[stride * size], size, size, stride) is null,
            "全透明图标不应裁切");

        var full = Filled(size, 0, 0, size, size);
        Check(IconNormalizationRules.FindSquareCrop(full, size, size, stride) is null, "铺满的图标无需裁切");

        // Art in a 6×4 block at (2,3): crop is a 6×6 square centred on it and kept inside the image.
        var offCentre = Filled(size, 2, 3, 6, 4);
        var crop = IconNormalizationRules.FindSquareCrop(offCentre, size, size, stride);
        Check(crop is { Size: 6, X: 2 } c && c.Y is 2, $"偏离中心的图标应按内容居中裁成正方形，实际 {crop}");

        // Art touching the right edge: the square shifts left instead of leaving the image.
        var edge = Filled(size, 12, 6, 4, 2);
        var edgeCrop = IconNormalizationRules.FindSquareCrop(edge, size, size, stride);
        Check(edgeCrop is { Size: 4, X: 12 } e && e.Y + e.Size <= size, $"贴边内容的裁切框应留在图片内，实际 {edgeCrop}");

        // Faint halo pixels below the threshold do not count as art.
        var halo = Filled(size, 4, 4, 8, 8);
        halo[3] = IconNormalizationRules.AlphaThreshold;
        Check(IconNormalizationRules.FindSquareCrop(halo, size, size, stride) is { X: 4, Y: 4, Size: 8 },
            "低于阈值的半透明边不应计入内容");

        Check(IconNormalizationRules.FindSquareCrop(new byte[4], size, size, stride) is null, "缓冲区不足时应放弃裁切");

        // A wide image filled edge to edge: no square inside it holds the art, so nothing is cut off.
        const int wideW = 8, wideH = 4, wideStride = wideW * 4;
        var wide = new byte[wideStride * wideH];
        for (var i = 3; i < wide.Length; i += 4) wide[i] = 255;
        Check(IconNormalizationRules.FindSquareCrop(wide, wideW, wideH, wideStride) is null,
            "非正方形图片里装不下内容时不应裁掉内容");
    }

    private static byte[] Filled(int size, int x, int y, int w, int h)
    {
        var pixels = new byte[size * size * 4];
        for (var row = y; row < y + h; row++)
            for (var col = x; col < x + w; col++)
                pixels[(row * size + col) * 4 + 3] = 255;
        return pixels;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

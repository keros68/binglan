using System.IO;
using System.Text;
using System.Text.Json;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

internal static class DisplayProfileTests
{
    private static readonly LayoutScreen Laptop = new("Laptop", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 96, true);

    internal static void LegacySameGeometry()
    {
        var home = new DisplayProfile([Laptop], false, false);
        var office = new DisplayProfile([Laptop with { Id = "Office" }], false, false);
        var position = new WindowPlacement();
        var previous = new PixelRect(60, 80, 460, 380);
        var edited = new PixelRect(1100, 420, 1500, 720);
        DisplayLayoutRules.Remember(position, home.GeometryKey, previous);
        var unidentified = new DisplayProfile([Laptop with { Id = string.Empty }], false, false);
        DisplayLayoutRules.Capture(position, unidentified, edited);
        DisplayLayoutRules.Capture(position, new DisplayProfile([Laptop], false, true), edited);
        Check(Recall(position, home) == previous && Recall(position, unidentified) == edited,
            "无法辨认的屏幕与远程会话不能认领本地旧位置");
        DisplayLayoutRules.Capture(position, home, previous);
        Check(!DisplayLayoutRules.TryRecall(position, office.LayoutKey, out _),
            "旧位置只能归入首次识别的屏幕");
        DisplayLayoutRules.Remember(position, home.LayoutKey, edited, home);
        Check(!DisplayLayoutRules.TryRecall(position, office.LayoutKey, out _)
            && DisplayLayoutRules.Project(position, office) == edited,
            "新屏应继承用户最近摆好的位置，不能抢用旧版同分辨率记录");
        DisplayLayoutRules.Capture(position, office, edited);
        Check(Recall(position, office) == edited && Recall(position, home) == edited,
            "首次保存新屏时不能再次采用旧位置");
        var independent = new DisplayProfile([Laptop], true, false);
        Check(!DisplayLayoutRules.TryRecall(position, independent.LayoutKey, out _),
            "共用桌面认领的旧位置不能在独立桌面重复使用");
        var component = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.Weather);
        DisplayLayoutRules.Remember(component.Placement, home.GeometryKey, previous);
        var preset = new WindowPlacement();
        DisplayLayoutRules.Remember(preset, home.LayoutKey, edited, home);
        DisplayLayoutRules.ApplyPresetPlacement(component, preset, home.LayoutKey);
        Check(Recall(component.Placement, home) == edited
            && !DisplayLayoutRules.TryRecall(component.Placement, office.LayoutKey, out _),
            "应用预设也应替换同分辨率的未迁移旧记录");
    }

    internal static void LegacyTemporaryResolution()
    {
        var low = new DisplayProfile([Laptop], false, false);
        var high = new DisplayProfile([Laptop with
        {
            Bounds = new(0, 0, 3840, 2160), WorkingArea = new(0, 0, 3840, 2100), Dpi = 144
        }], false, false);
        var small = new PixelRect(120, 140, 520, 440);
        var original = new PixelRect(3040, 1400, 3640, 1850);
        foreach (var hasLowerResolution in new[] { false, true })
        {
            var p = new WindowPlacement();
            DisplayLayoutRules.Remember(p, high.GeometryKey, original);
            if (hasLowerResolution) DisplayLayoutRules.Remember(p, low.GeometryKey, small);
            DisplayLayoutRules.Capture(p, low, small);
            p = JsonSerializer.Deserialize<WindowPlacement>(JsonSerializer.Serialize(ScreenProfileAccessor.ClonePlacement(p)))!;
            var manuallyEdited = ScreenProfileAccessor.ClonePlacement(p);
            DisplayLayoutRules.Remember(manuallyEdited, low.LayoutKey, small, low);
            Check(!DisplayLayoutRules.TryRecall(manuallyEdited, high.LayoutKey, out _)
                && DisplayLayoutRules.Project(manuallyEdited, high) is { } projected && projected != original,
                "在低分辨率下主动摆好卡片后，未迁移的 4K 位置不应覆盖本屏新布局");
            Check(Recall(p, high) == original, "1080p 自动保存和重启后仍应读到 4K 原位置");
            DisplayLayoutRules.Capture(p, high, new PixelRect(300, 400, 900, 850));
            Check(Recall(p, high) == original && Recall(p, low) == small,
                "用户没有调整时应能往返两个已迁移的位置");
            DisplayLayoutRules.Remember(p, low.LayoutKey, new PixelRect(40, 50, 440, 350), low);
            Check(!DisplayLayoutRules.TryRecall(p, high.LayoutKey, out _) && DisplayLayoutRules.Project(p, high) != original,
                "主动调整后以本屏新位置为准，不能反复套用旧分辨率");
        }
    }

    internal static void LastActiveDisplay()
    {
        var a = new DisplayProfile([Laptop], false, false);
        var b = new DisplayProfile([Laptop with { Id = "B" }], false, false);
        var c = new DisplayProfile([Laptop with { Id = "C" }], false, false);
        var p = new WindowPlacement();
        var first = new PixelRect(60, 80, 460, 380);
        var second = new PixelRect(1100, 420, 1500, 720);
        DisplayLayoutRules.Remember(p, a.LayoutKey, first, a);
        DisplayLayoutRules.Remember(p, b.LayoutKey, second, b);
        DisplayLayoutRules.Capture(p, a, second);
        DisplayLayoutRules.Capture(p, new DisplayProfile([Laptop], false, true), second);
        p = JsonSerializer.Deserialize<WindowPlacement>(JsonSerializer.Serialize(p))!;
        Check(DisplayLayoutRules.Project(p, c) == first && Recall(p, a) == first && Recall(p, b) == second,
            "A → B → A 后接新屏应使用 A 的位置，且不采用后续远程位置");
    }

    internal static void IndependentGather()
    {
        foreach (var offset in new[] { 0, -2560 })
        {
            var wide = Laptop with
            {
                Bounds = new(offset, 0, offset + 2560, 1440),
                WorkingArea = new(offset, 0, offset + 2560, 1400), IsPrimary = offset == 0
            };
            var left = offset == 0 ? 0 : -1366;
            var small = wide with
            {
                Bounds = new(left, 0, left + 1366, 768), WorkingArea = new(left, 0, left + 1366, 728)
            };
            var main = Laptop with { Id = "main" };
            var old = new DisplayProfile(offset == 0 ? [wide] : [main, wide], true, false);
            var current = new DisplayProfile(offset == 0 ? [small] : [main, small], true, false);
            var first = new WindowPlacement();
            var second = new WindowPlacement();
            var a = new PixelRect(offset + 100, 100, offset + 500, 350);
            var b = new PixelRect(offset + 540, 100, offset + 940, 350);
            DisplayLayoutRules.Remember(first, old.LayoutKey, a, old);
            DisplayLayoutRules.Remember(second, old.LayoutKey, b, old);
            var x = DisplayLayoutRules.Project(first, current)!.Value;
            var y = DisplayLayoutRules.Project(second, current)!.Value;
            Check(!a.Intersects(b) && x.Intersects(y), "缩小工作区应触发投影重叠");
            var targets = DisplayLayoutRules.GatherOnMonitor([(first, x), (second, y)], current.LayoutKey, small.WorkingArea);
            Check(!targets[0].Intersects(targets[1])
                && targets.All(t => t.Left >= left && t.Right <= left + 1366 && t.Top >= 0 && t.Bottom <= 728),
                "工作区有空位时应在各自屏幕内避开，兼容副屏负坐标");
            DisplayLayoutRules.Capture(second, current, targets[1]);
            Check(Recall(second, old) == b, "小屏避让不能覆盖原分辨率位置");
            DisplayLayoutRules.Remember(second, current.LayoutKey, y, current);
            var pinned = DisplayLayoutRules.GatherOnMonitor([(first, x), (second, y)], current.LayoutKey, small.WorkingArea);
            Check(pinned[1] == y && !pinned[0].Intersects(y), "已记住的卡片应优先保留，其他卡片避让");
            DisplayLayoutRules.Remember(first, current.LayoutKey, x, current);
            var exact = DisplayLayoutRules.GatherOnMonitor([(first, x), (second, y)], current.LayoutKey, small.WorkingArea);
            Check(exact[0] == x && exact[1] == y, "用户有意重叠的已记忆卡片不应被挪动");
        }
    }

    internal static void ReservedEdgeSize()
    {
        var screen = Laptop with { Dpi = 144 };
        foreach (var independent in new[] { true, false })
        {
            var profile = new DisplayProfile([screen], independent, false);
            foreach (var work in new[]
            {
                screen.WorkingArea with { Top = 60 },
                screen.WorkingArea with { Left = 80 },
                screen.WorkingArea with { Bottom = 960 }
            })
            {
                var p = new WindowPlacement { Width = 400, Height = 200 };
                var top = work.Bottom == 960 ? 720 : 0;
                var original = new PixelRect(0, top, 450, top + 300);
                var pushed = PlacementResolver.KeepOutOfReservedEdges(original, screen.Bounds, work);
                Check(pushed != original, "预留边缘应触发临时避让");
                var edited = DisplayLayoutRules.RememberEditedSize(p, profile, pushed,
                    independent ? screen.Bounds : null, original);
                var resized = original with { Right = 600 };
                Check(edited == resized, "只改宽度应按所属屏缩放，并保留避让前的角点");
                DisplayLayoutRules.Capture(p, profile, PlacementResolver.KeepOutOfReservedEdges(resized, screen.Bounds, work));
                Check(Recall(p, profile) == resized, "避让期间自动保存不能改写新尺寸和原位置");
            }
        }
    }

    internal static void HiddenCardSize()
    {
        var primary = Laptop with { Dpi = 144 };
        var secondary = Laptop with
        {
            Id = "other", IsPrimary = false, Bounds = new(1920, 0, 4480, 1440), WorkingArea = new(1920, 0, 4480, 1400)
        };
        foreach (var independent in new[] { true, false })
        {
            var profile = new DisplayProfile([primary, secondary], independent, false);
            var p = new WindowPlacement { Left = 2000, Top = 100, Width = 400, Height = 200 };
            DisplayLayoutRules.Remember(p, profile.LayoutKey, new(2000, 100, 2320, 300), profile);
            DisplayLayoutRules.RememberEditedSize(p, profile, null, independent ? secondary.Bounds : null);
            Check(Recall(p, profile) == new PixelRect(2000, 100, 2400, 300)
                && p.DisplayLayouts.Single().Source?.Dpi == 96, "隐藏副屏卡片应保留原角点并使用 100% 缩放");
            var live = new PixelRect(2250, 400, 2650, 600);
            DisplayLayoutRules.RememberEditedSize(p, profile, live, independent ? secondary.Bounds : null);
            Check(Recall(p, profile) == live, "显示的卡片按实时角点修改尺寸");
        }
        var desktop = new DisplayProfile([primary, secondary], true, false);
        var unshown = new WindowPlacement { Width = 400, Height = 200 };
        ScreenProfileAccessor.RecordMonitorLocalPlacement(unshown, new(2200, 100, 2600, 300), secondary.WorkingArea, 96);
        DisplayLayoutRules.RememberEditedSize(unshown, desktop, null, secondary.Bounds);
        Check(Recall(unshown, desktop) == new PixelRect(2200, 100, 2600, 300), "无窗口和精确记录时按所属屏相对位置恢复");
    }

    internal static void Run()
    {
        var laptop = new LayoutScreen(@"DISPLAY#LAPTOP#123", new(0, 0, 1920, 1200), new(0, 40, 1920, 1160), 96, true);
        var office = new LayoutScreen(@"DISPLAY#DELL#456", new(1920, 0, 4480, 1440), new(1920, 40, 4480, 1400), 120, false);
        var shared = new DisplayProfile([laptop, office], false, false);
        var reverse = new DisplayProfile([office, laptop], false, false);
        Check(shared.HasReliableIdentity && shared.Screens.All(screen => screen.Id.Length == 32),
            "唯一物理身份应脱敏成固定长度哈希");
        Check(shared.Key == reverse.Key && shared.LayoutKey == reverse.LayoutKey,
            "枚举顺序变化不能另建显示器方案");
        Check(!shared.Key.Contains('|') && !shared.LayoutKey.Contains("DELL", StringComparison.Ordinal)
            && !shared.Screens.Any(screen => screen.Id.Contains("DISPLAY", StringComparison.Ordinal)),
            "方案与屏幕身份不得包含原始设备路径");

        var resized = new DisplayProfile([laptop with { Bounds = new(0, 0, 2560, 1600), Dpi = 144 },
            office with { Bounds = new(2560, -200, 6400, 1960), Dpi = 168 }], false, false);
        Check(shared.Key == resized.Key && shared.LayoutKey != resized.LayoutKey,
            "分辨率、缩放和坐标变化保留同一方案，同时区分实时像素排列");
        Check(shared.Key != new DisplayProfile([laptop, office with { IsPrimary = true }], false, false).Key,
            "主屏选择变化应匹配各自的方案");
        Check(shared.Key != new DisplayProfile([laptop, office], true, false).Key,
            "共用与每屏独立桌面应隔离位置记录");
        Check(new DisplayProfile([laptop], false, false).Key
            != new DisplayProfile([laptop with { Id = office.Id }], false, false).Key,
            "同分辨率和缩放的不同物理显示器应各有方案");
        Check(new DisplayProfile([laptop with { Id = "  display#laptop#123  " }], false, false).Key
            == new DisplayProfile([laptop], false, false).Key, "设备路径应忽略大小写和边界空白");

        var third = office with { Id = @"DISPLAY#DELL#789", Bounds = new(4480, 0, 7040, 1440) };
        var triple = new DisplayProfile([laptop, office, third], false, false);
        var swapped = new DisplayProfile([laptop, office with { Bounds = third.Bounds }, third with { Bounds = office.Bounds }], false, false);
        Check(triple.Key == swapped.Key && triple.GeometryKey == swapped.GeometryKey && triple.LayoutKey != swapped.LayoutKey,
            "相同规格的副屏互换位置时，不能精确命中另一物理屏的像素位置");

        var unknown = new DisplayProfile([laptop with { Id = string.Empty }], false, false);
        var remote = new DisplayProfile([laptop], false, true);
        Check(!unknown.HasReliableIdentity && unknown.Screens[0].Id.StartsWith("unknown:", StringComparison.Ordinal)
            && unknown.Key != new DisplayProfile([laptop], false, false).Key,
            "未知身份必须与可靠物理档案隔离");
        Check(!new DisplayProfile([laptop, office with { Id = laptop.Id }], false, false).HasReliableIdentity,
            "重复设备身份不能作为可靠物理归属");
        Check(!remote.HasReliableIdentity && remote.Key != unknown.Key
            && remote.Key == new DisplayProfile([laptop with { Id = office.Id }], false, true).Key,
            "远程身份按虚拟屏顺序识别，并与本地和未知本地档案隔离");
        var empty = new DisplayProfile([], false, false);
        Check(empty.Key.Length == 0 && empty.LayoutKey.Length == 0 && empty.GeometryKey.Length == 0
            && empty.FindScreen(new(0, 0, 10, 10)) is null, "没有屏幕时不得建立布局记录");

        Check(shared.FindScreen(new(1800, 100, 2300, 500))?.Id == shared.Screens[1].Id,
            "跨屏卡片应按最大交集选择来源屏幕");
        Check(shared.FindScreen(new(-500, -500, -100, -100)) is null
            && shared.FindScreen(default) is null, "离屏或无面积的卡片没有来源屏幕");

        var shifted = new DisplayProfile([laptop with
        {
            Bounds = new(-1920, -200, 0, 1000), WorkingArea = new(-1920, -160, 0, 960)
        }], false, false);
        var card = new PixelRect(1300, 120, 1780, 420);
        var projected = shifted.Project(shared.Screens[0].Id, card, laptop.WorkingArea, laptop.Dpi);
        Check(projected == new PixelRect(-620, -80, -140, 220),
            "工作区大小和 DPI 不变时应精确平移，保留卡片像素尺寸");
        Check(shifted.Project("missing", card, laptop.WorkingArea, laptop.Dpi) == projected,
            "来源屏不存在时应在主屏适配");
        Check(shifted.Project(shared.Screens[1].Id, card, laptop.WorkingArea, laptop.Dpi, shared.Screens[1].Id) is null,
            "指定独立屏缺席时不能把卡片投影到其他屏幕");
        Check(shifted.Project("missing", card, laptop.WorkingArea, laptop.Dpi, shifted.Screens[0].Id) == projected,
            "明确指定的屏幕优先于来源屏幕");
        Check(shifted.Project(null, default, laptop.WorkingArea, 96) is null
            && shifted.Project(null, card, default, 96) is null,
            "没有有效来源矩形或工作区时必须保留现有布局");

        var smaller = new DisplayProfile([laptop with { Bounds = new(0, 0, 640, 480), WorkingArea = new(0, 0, 640, 440) }], false, false);
        var adapted = smaller.Project(shared.Screens[0].Id, card, laptop.WorkingArea, laptop.Dpi);
        Check(adapted is { } visible && visible.Width == card.Width && visible.Height == card.Height
            && visible.Left >= 0 && visible.Top >= 0 && visible.Right <= 640 && visible.Bottom <= 440,
            "较小工作区中可容纳的卡片应保留尺寸并完整可见");
        var scaled = new DisplayProfile([laptop with { Dpi = 144 }], false, false);
        var enlarged = scaled.Project(shared.Screens[0].Id, card, laptop.WorkingArea, laptop.Dpi);
        Check(enlarged is { Width: 720, Height: 450 }, "跨 DPI 投影应保留卡片逻辑尺寸");

        TestUserPlacementAndAutomaticCapture(laptop);
        TestRemoteAndDesktopIsolation(laptop);
        TestPresetAndPlacementClone(laptop);
        TestCopyAndThemeIsolation(laptop, office);
        TestPersistenceAndLegacyMigration(laptop);
    }

    private static void TestUserPlacementAndAutomaticCapture(LayoutScreen screen)
    {
        var home = new DisplayProfile([screen], false, false);
        var office = new DisplayProfile([screen with { Id = "DISPLAY#OFFICE#789" }], false, false);
        var placement = new WindowPlacement();
        var homeSpot = new PixelRect(1320, 100, 1800, 400);
        var officeSpot = new PixelRect(120, 600, 600, 900);
        DisplayLayoutRules.Remember(placement, home.LayoutKey, homeSpot, home);
        DisplayLayoutRules.Remember(placement, office.LayoutKey, officeSpot, office);
        Check(Recall(placement, home) == homeSpot && Recall(placement, office) == officeSpot,
            "同分辨率的家中和办公室显示器应分别恢复用户布局");

        for (var index = 0; index < 5; index++)
            DisplayLayoutRules.Capture(placement, home, new PixelRect(200 + index, 200, 680 + index, 500));
        Check(Recall(placement, home) == homeSpot,
            "普通保存、退出采集或系统重复挪动不能覆盖已经确认的位置");

        var smaller = new DisplayProfile([screen with
        {
            Bounds = new(0, 0, 1280, 800), WorkingArea = new(0, 40, 1280, 760), Dpi = 120
        }], false, false);
        var projected = DisplayLayoutRules.Project(placement, smaller);
        Check(projected is { Width: 600, Height: 375 } bounded
            && bounded.Left >= 0 && bounded.Top >= 40 && bounded.Right <= 1280 && bounded.Bottom <= 760,
            "同一块屏降低分辨率并改变 DPI 时应保留逻辑尺寸并适配可用工作区");
        DisplayLayoutRules.Capture(placement, smaller, projected!.Value);
        Check(Recall(placement, home) == homeSpot && !DisplayLayoutRules.TryRecall(placement, smaller.LayoutKey, out _)
            && placement.DisplayLayouts.Count == 2,
            "临时分辨率的自动投影不能建立另一条用户位置或覆盖原布局");

        var changed = new PixelRect(180, 200, 780, 575);
        DisplayLayoutRules.Remember(placement, smaller.LayoutKey, changed, smaller);
        Check(Recall(placement, smaller) == changed && !DisplayLayoutRules.TryRecall(placement, home.LayoutKey, out _)
            && Recall(placement, office) == officeSpot && placement.DisplayLayouts.Count == 2,
            "用户主动调整应替换同一物理环境的布局，并保留另一块屏的位置");
        var back = DisplayLayoutRules.Project(placement, home);
        Check(back is { Width: 480, Height: 300 }, "回到原分辨率时应从用户最新确认的位置投影");

        var unknown = new DisplayProfile([screen with { Id = string.Empty }], false, false);
        var changedUnknown = new PixelRect(80, 120, 560, 420);
        DisplayLayoutRules.Capture(placement, unknown, changedUnknown);
        DisplayLayoutRules.Remember(placement, unknown.LayoutKey, changedUnknown, unknown);
        DisplayLayoutRules.Capture(placement, unknown, homeSpot);
        Check(Recall(placement, unknown) == changedUnknown && Recall(placement, office) == officeSpot
            && Recall(placement, smaller) == changed,
            "未知屏幕的主动调整和自动采集不得写入可靠物理显示器的方案");
    }

    private static void TestRemoteAndDesktopIsolation(LayoutScreen screen)
    {
        var local = new DisplayProfile([screen], false, false);
        var independent = new DisplayProfile([screen], true, false);
        var placement = new WindowPlacement();
        var localSpot = new PixelRect(1300, 120, 1780, 420);
        var independentSpot = new PixelRect(100, 600, 580, 900);
        DisplayLayoutRules.Remember(placement, local.LayoutKey, localSpot, local);
        DisplayLayoutRules.Remember(placement, independent.LayoutKey, independentSpot, independent);
        for (var index = 0; index < 30; index++)
        {
            var width = 1000 + index * 20;
            var remote = new DisplayProfile([screen with
            {
                Bounds = new(0, 0, width, 900), WorkingArea = new(0, 0, width, 860), Dpi = 96
            }], false, true);
            DisplayLayoutRules.Capture(placement, remote, new PixelRect(10, 20, 490, 320));
            DisplayLayoutRules.Remember(placement, remote.LayoutKey, new PixelRect(100 + index, 100, 580 + index, 400), remote);
            DisplayLayoutRules.Capture(placement, remote, new PixelRect(20, 30, 500, 330));
        }
        Check(Recall(placement, local) == localSpot && Recall(placement, independent) == independentSpot,
            "远程反复改变分辨率及拖动不得挤掉本机布局，共用与独立桌面互不覆盖");

        var unfamiliar = new DisplayProfile([screen with { Id = "DISPLAY#NEW-OFFICE#222" }], false, false);
        Check(DisplayLayoutRules.Project(placement, unfamiliar) == localSpot,
            "首次到新共用屏幕应从共用本地位置适配，不能采用独立桌面或更新的远程记录");
        var remoteOnly = new WindowPlacement();
        var oneRemote = new DisplayProfile([screen], false, true);
        DisplayLayoutRules.Remember(remoteOnly, oneRemote.LayoutKey, new PixelRect(20, 30, 500, 330), oneRemote);
        Check(DisplayLayoutRules.Project(remoteOnly, unfamiliar) is null,
            "只有远程历史时，新本地环境不能把远程布局当作来源");
    }

    private static void TestPresetAndPlacementClone(LayoutScreen screen)
    {
        var home = new DisplayProfile([screen], false, false);
        var office = new DisplayProfile([screen with { Id = "DISPLAY#OFFICE#789" }], false, false);
        var resizedHome = new DisplayProfile([screen with { Dpi = 120 }], false, false);
        var component = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.Weather);
        var homeSpot = new PixelRect(1200, 120, 1680, 420);
        var officeSpot = new PixelRect(80, 600, 560, 900);
        DisplayLayoutRules.Remember(component.Placement, home.LayoutKey, homeSpot, home);
        DisplayLayoutRules.Remember(component.Placement, office.LayoutKey, officeSpot, office);
        var copy = ScreenProfileAccessor.ClonePlacement(component.Placement);
        Check(copy.DisplayLayouts[0].Source == component.Placement.DisplayLayouts[0].Source
            && copy.DisplayLayouts[0].Source?.ScreenId == home.Screens[0].Id,
            "克隆位置必须保留用于重启投影的来源工作区、缩放与屏幕身份");
        copy.DisplayLayouts[0].Left = 99;
        copy.DisplayLayouts[0].Source = copy.DisplayLayouts[0].Source! with { Left = -2000 };
        Check(Recall(component.Placement, home) == homeSpot
            && component.Placement.DisplayLayouts[0].Source?.Left == screen.WorkingArea.Left,
            "修改克隆的位置和来源信息不能影响原布局");

        DisplayLayoutRules.ApplyPresetPlacement(component, new WindowPlacement { Left = 150, Top = 180, Width = 320, Height = 240 }, resizedHome.LayoutKey);
        Check(!DisplayLayoutRules.TryRecall(component.Placement, home.LayoutKey, out _)
            && Recall(component.Placement, office) == officeSpot,
            "应用预设应更新当前物理显示环境，保留办公室的布局");
        var presetSpot = new PixelRect(188, 225, 588, 525);
        DisplayLayoutRules.Capture(component.Placement, resizedHome, presetSpot);
        Check(Recall(component.Placement, resizedHome) == presetSpot
            && Recall(component.Placement, office) == officeSpot,
            "预设应用后的首次采集应记住本环境的新位置");
    }

    private static void TestCopyAndThemeIsolation(LayoutScreen laptop, LayoutScreen office)
    {
        var state = LocalStateStore.CreateDefault();
        var shared = new DisplayProfile([laptop, office], false, false);
        var independent = new DisplayProfile([laptop, office], true, false);
        var solo = new DisplayProfile([laptop], false, false);
        var weather = state.DesktopExperience.GetComponent(DesktopComponentKind.Weather);
        var spot = new PixelRect(1120, 200, 1520, 440);
        var otherSpot = new PixelRect(40, 300, 400, 600);
        DisplayLayoutRules.Remember(weather.Placement, shared.LayoutKey, spot, shared);
        DisplayLayoutRules.Remember(weather.Placement, solo.LayoutKey, otherSpot, solo);
        var target = ScreenProfileAccessor.EnsureScreenProfile(state, office.Id);
        var (bounds, _) = ScreenProfileAccessor.CopyScreenCardSettings(state,
            (null, laptop.WorkingArea, laptop.Dpi), (office.Id, office.WorkingArea, office.Dpi),
            independent.LayoutKey, shared.LayoutKey);
        var copied = target.Experience.GetComponent(DesktopComponentKind.Weather).Placement;
        Check(bounds[DesktopComponentKind.Weather] is { Width: 500, Height: 300 } targetSpot
            && Recall(copied, independent) == targetSpot
            && !DisplayLayoutRules.TryRecall(copied, shared.LayoutKey, out _)
            && Recall(weather.Placement, shared) == spot,
            "复制主屏并开启独立桌面时应从共用方案读取，只写入副屏的独立方案");

        var area = new ThemeArea(0, 0, 1920, 1120);
        var package = ThemeRules.Export(state, "布局", area, new Version(1, 0, 0));
        var json = JsonSerializer.Serialize(package);
        Check(!json.Contains(shared.Key) && !json.Contains(shared.Screens[0].Id),
            "导出主题不能携带本机显示器方案或来源屏幕身份");
        ThemeRules.ApplyVisuals(package, state.DesktopExperience, area, shared.LayoutKey);
        Check(Recall(weather.Placement, solo) == otherSpot
            && !DisplayLayoutRules.TryRecall(weather.Placement, shared.LayoutKey, out _),
            "导入主题时只更新当前组合，保留笔记本单屏的位置");
    }

    private static void TestPersistenceAndLegacyMigration(LayoutScreen screen)
    {
        var temp = Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"display-profile-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(temp);
            var local = new DisplayProfile([screen], false, false);
            var remote = new DisplayProfile([screen], false, true);
            var legacySpot = new PixelRect(1300, 120, 1780, 420);
            var oldHigh = new DisplayProfile([screen with
            {
                Bounds = new(0, 0, 3840, 2160), WorkingArea = new(0, 0, 3840, 2100), Dpi = 144
            }], false, false);
            var highSpot = new PixelRect(2800, 180, 3520, 630);
            var note = new NoteWidgetState { Content = "本次工作内容", Placement = new WindowPlacement() };
            DisplayLayoutRules.Remember(note.Placement, local.GeometryKey, legacySpot);
            DisplayLayoutRules.Remember(note.Placement, oldHigh.GeometryKey, highSpot);
            var legacy = new AppState { SchemaVersion = 82, NoteWidgets = [note], OnboardingCompleted = true };
            var store = new LocalStateStore(temp);
            File.WriteAllText(store.StatePath, JsonSerializer.Serialize(legacy), new UTF8Encoding(false));
            var migrated = store.Load();
            var loadedNote = migrated.NoteWidgets.Single();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion
                && Recall(loadedNote.Placement, local) == legacySpot
                && !DisplayLayoutRules.TryRecall(loadedNote.Placement, remote.LayoutKey, out _),
                "v82 几何记录应在本地兼容读取，不能被远程环境直接继承");
            DisplayLayoutRules.Capture(loadedNote.Placement, local, new PixelRect(10, 50, 490, 350));
            Check(Recall(loadedNote.Placement, local) == legacySpot
                && loadedNote.Placement.DisplayLayouts.Any(entry => entry.Layout == local.LayoutKey && entry.Source is not null)
                && !DisplayLayoutRules.TryRecall(loadedNote.Placement, local.GeometryKey, out _),
                "识别本地屏幕后应保留旧坐标和来源，旧记录不能再次分配给其他显示器");
            var sourceBeforeSave = loadedNote.Placement.DisplayLayouts.Single(entry => entry.Layout == local.LayoutKey).Source;
            var localProjection = DisplayLayoutRules.Project(loadedNote.Placement, new DisplayProfile([screen with
            {
                Id = "DISPLAY#NEW-SCREEN#333", Bounds = new(0, 0, 2560, 1600), WorkingArea = new(0, 40, 2560, 1560), Dpi = 144
            }], false, false));
            loadedNote.Content = "远程办公时新增内容";
            DisplayLayoutRules.Remember(loadedNote.Placement, remote.LayoutKey, new PixelRect(20, 60, 500, 360), remote);
            store.Save(migrated);

            var restartedState = new LocalStateStore(temp).Load();
            var restarted = restartedState.NoteWidgets.Single();
            Check(Recall(restarted.Placement, local) == legacySpot && Recall(restarted.Placement, oldHigh) == highSpot
                && restarted.Placement.DisplayLayouts.Single(entry => entry.Layout == local.LayoutKey).Source == sourceBeforeSave
                && restarted.Content == "远程办公时新增内容" && restartedState.NoteWidgets.Count == 1,
                "重启应保留正式位置及来源，同时保留新的便签内容且不增建卡片");
            var newOffice = new DisplayProfile([screen with
            {
                Id = "DISPLAY#NEW-SCREEN#333", Bounds = new(0, 0, 2560, 1600), WorkingArea = new(0, 40, 2560, 1560), Dpi = 144
            }], false, false);
            Check(localProjection is not null && DisplayLayoutRules.Project(restarted.Placement, newOffice) == localProjection,
                "重启后首次到新屏幕，应从保存的本地来源适配并忽略更新的远程历史");
            var smaller = new DisplayProfile([screen with
            {
                Bounds = new(0, 0, 1280, 800), WorkingArea = new(0, 40, 1280, 760), Dpi = 120
            }], false, false);
            var temporary = DisplayLayoutRules.Project(restarted.Placement, smaller);
            Check(temporary is not null, "恢复后的来源应足以投影到临时分辨率");
            DisplayLayoutRules.Capture(restarted.Placement, smaller, temporary!.Value);
            new LocalStateStore(temp).Save(restartedState);
            Check(Recall(new LocalStateStore(temp).Load().NoteWidgets.Single().Placement, local) == legacySpot,
                "临时分辨率下保存并重启不能覆盖用户在本机的原位置");
            Check(!File.ReadAllText(store.StatePath, Encoding.UTF8).Contains(screen.Id, StringComparison.Ordinal),
                "真实序列化文件不得包含原始显示器身份");
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static PixelRect Recall(WindowPlacement placement, DisplayProfile profile)
    {
        Check(DisplayLayoutRules.TryRecall(placement, profile.LayoutKey, out var bounds), "应能精确恢复当前显示环境的位置");
        return bounds;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class LauncherIdentityTests
{
    public static void Run()
    {
        TestChromeAndProfileGrouping();
        TestAumidAndOneNoteVariants();
        TestFileAndAppSeparation();
        TestPreferDisplayName();
        TestArgumentCaseAndEmptyFallback();
        TestStripBenignArguments();
        TestWin11LaunchOriginAumidSquirrelAndBridgeDeduplication();
        TestFindLaunchVariantFamilies();
        TestReadabilityMatrix();
        TestAppearancePreservesIceBlueStyle();
        TestFavoritePreferencesAndFileSize();
        TestPinCopy();
        TestElevationRules();
    }

    private static void TestChromeAndProfileGrouping()
    {
        var chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        var entries = new[]
        {
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, null, "Google Chrome"),
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, "--source-shortcut-location=start-menu", "Google Chrome"),
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, "", "Google Chrome"),
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, "--profile-directory=\"Profile 1\"", "工作 - Chrome")
        };

        var groups = LauncherIdentityRules.Group(entries, item => item);
        Check(groups.Count == 2, $"Chrome 三个普通来源应合并为 1 组，多账号单独 1 组，实际 {groups.Count} 组");
        Check(groups[0].Count == 3 && groups[0][0].Arguments is null, "Chrome 第一组应合并三个来源并保持首次出现顺序");
        Check(groups[1].Count == 1 && groups[1][0].DisplayName == "工作 - Chrome", "多账号配置应独立保留");
    }

    private static void TestAumidAndOneNoteVariants()
    {
        var edgeExe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        var withAumid = new LauncherIdentityInput(edgeExe, "MSEdge", null, edgeExe, null, "Microsoft Edge");
        var startMenuEdge = new LauncherIdentityInput(edgeExe, null, null, edgeExe, "--source-shortcut-location=start-menu", "Microsoft Edge");
        var edgeGroups = LauncherIdentityRules.Group([withAumid, startMenuEdge], item => item);
        Check(edgeGroups.Count == 1 && edgeGroups[0].Count == 2, "带 AUMID 且带 exe 的 Dock 项应与开始菜单同 exe 项合并");

        var oneNoteExe = @"C:\Program Files\Microsoft Office\root\Office16\ONENOTE.EXE";
        var oneNote = new LauncherIdentityInput(oneNoteExe, null, null, oneNoteExe, null, "OneNote");
        var sticky = new LauncherIdentityInput(oneNoteExe, null, null, oneNoteExe, "/memoryWindow start", "Sticky Notes (new)");
        var officeGroups = LauncherIdentityRules.Group([oneNote, sticky], item => item);
        Check(officeGroups.Count == 2, "OneNote 与 Sticky Notes (new) 参数不同应保持为 2 组");
    }

    private static void TestFileAndAppSeparation()
    {
        var fileLower = new LauncherIdentityInput(null, null, null, @"c:\tools\demo.exe", null, "demo.exe");
        var fileUpper = new LauncherIdentityInput(null, null, null, @"C:\Tools\DEMO.EXE", null, "demo.exe");
        var appEntry = new LauncherIdentityInput(@"C:\Tools\demo.exe", null, null, @"C:\Tools\demo.exe", null, "demo.exe");

        var groups = LauncherIdentityRules.Group([fileLower, fileUpper, appEntry], item => item);
        Check(groups.Count == 2 && groups[0].Count == 2 && groups[1].Count == 1,
            "大小写不同的同路径文件应合并，但 path: 文件与 exe: 应用即使同路径也不得合并");
    }

    private static void TestPreferDisplayName()
    {
        var dingExe = @"D:\App\GRP\DingtalkLauncher.exe";
        var dockItem = new LauncherIdentityInput(dingExe, null, null, dingExe, null, "DingtalkLauncher");
        var shortcutItem = new LauncherIdentityInput(dingExe, null, null, dingExe, null, "钉钉");

        var groups = LauncherIdentityRules.Group([dockItem, shortcutItem], item => item);
        Check(groups.Count == 1 && groups[0].Count == 2, "DingtalkLauncher 与 钉钉 同 exe 且无参数应合并为 1 组");
        Check(LauncherIdentityRules.PreferDisplayName("DingtalkLauncher", dingExe, ["钉钉"]) == "钉钉",
            "主名称与 exe 文件名一致时应优先采用快捷方式友好名称");
        Check(LauncherIdentityRules.PreferDisplayName("微信", @"D:\App\Weixin\Weixin.exe", ["WeChat"]) == "微信",
            "主名称已是友好名称时应保持原样");
    }

    private static void TestArgumentCaseAndEmptyFallback()
    {
        var exe = @"C:\Tools\app.exe";
        var lower = new LauncherIdentityInput(exe, null, null, exe, "--profile work", "SameName");
        var upper = new LauncherIdentityInput(exe, null, null, exe, "--profile Work", "SameName");
        var caseGroups = LauncherIdentityRules.Group([lower, upper], item => item);
        Check(caseGroups.Count == 2, "同 exe 同名但非空参数大小写不同不得合并");

        var noArgs = new LauncherIdentityInput(exe, null, null, exe, null, "SameName");
        var withArgs = new LauncherIdentityInput(exe, null, null, exe, "/x", "SameName");
        Check(LauncherIdentityRules.Group([noArgs, withArgs], item => item).Count == 1,
            "同 exe 同名时无参数项与带参数项应合并");
        Check(LauncherIdentityRules.Group([withArgs, noArgs], item => item).Count == 1,
            "同 exe 同名时带参数项在先也应与无参数项合并");
    }

    private static void TestStripBenignArguments()
    {
        Check(LauncherIdentityRules.StripBenignArguments("--source-shortcut-location=taskbar") == string.Empty,
            "单独的无害来源参数应被剥离为空串");
        Check(LauncherIdentityRules.StripBenignArguments("--profile-directory=\"Profile 1\" --source-shortcut-location=start-menu")
            == "--profile-directory=\"Profile 1\"",
            "剥离无害来源参数时应保留带空格引号的配置文件参数");
        Check(LauncherIdentityRules.StripBenignArguments("--launch-from=startmenu --brand-quark") == "--brand-quark",
            "应剥离 --launch-from 来源参数并保留业务参数");
        Check(LauncherIdentityRules.StripBenignArguments("/from:startmenu /product:4 /show") == "/product:4 /show",
            "应剥离 /from:startmenu 来源参数并保留其余参数");
        Check(LauncherIdentityRules.StripBenignArguments("/from desktop /mode=fast") == "/mode=fast",
            "应剥离双段式 /from desktop 来源参数");
        Check(LauncherIdentityRules.StripBenignArguments("/from:2024 --source=https://example.com")
            == "/from:2024 --source=https://example.com",
            "非快捷方式来源值的 /from 与 --source 不得误删");
        Check(LauncherIdentityRules.StripBenignArguments("/c run.bat /from:desktop", @"C:\Windows\System32\cmd.exe")
            == "/c run.bat /from:desktop",
            "命令壳/脚本包装器的参数不得当作启动来源统计参数剥离");
    }

    private static void TestWin11LaunchOriginAumidSquirrelAndBridgeDeduplication()
    {
        // 0. Two distinct non-empty launch variants must never collapse even if each has a matching no-arg entry.
        var chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        var profileGroups = LauncherIdentityRules.Group(
        [
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, "--profile-directory=\"Work\"", "Work"),
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, "--profile-directory=\"Home\"", "Home"),
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, null, "Work"),
            new LauncherIdentityInput(chromeExe, null, null, chromeExe, null, "Home")
        ], item => item);
        Check(profileGroups.Count == 2 && profileGroups[0].Count == 2 && profileGroups[1].Count == 2,
            $"不同非空参数的同程序变体即使各有同名无参项也不得跨变体合并，实际 {profileGroups.Count} 组");
        // 1. Launch-origin tracking arguments (Quark / WinMaster style) across Start Menu and Desktop.
        var quarkExe = @"D:\App\Quark\quark.exe";
        var quarkGroups = LauncherIdentityRules.Group(
        [
            new LauncherIdentityInput(quarkExe, null, null, quarkExe, "--launch-from=startmenu --brand-quark", "夸克"),
            new LauncherIdentityInput(quarkExe, null, null, quarkExe, "--launch-from=desktopicon --brand-quark", "夸克")
        ], item => item);
        Check(quarkGroups.Count == 1 && quarkGroups[0].Count == 2,
            $"仅启动来源参数不同的同应用快捷方式应合并为 1 项，实际 {quarkGroups.Count} 项");

        var winMasterExe = @"C:\Program Files (x86)\winmaster\wmtray.exe";
        var winMasterGroups = LauncherIdentityRules.Group(
        [
            new LauncherIdentityInput(winMasterExe, null, null, winMasterExe, "/from:startmenu /product:4 /show", "Windows优化大师"),
            new LauncherIdentityInput(winMasterExe, null, null, winMasterExe, "/from:shortcut /product:4 /show", "Windows 优化大师"),
            new LauncherIdentityInput(winMasterExe, null, null, winMasterExe, null, "Windows 优化大师")
        ], item => item);
        Check(winMasterGroups.Count == 1 && winMasterGroups[0].Count == 3,
            $"仅空格与来源参数不同的同应用快捷方式及无参 Dock 项应合并为 1 项，实际 {winMasterGroups.Count} 项");

        // 2. AUMID case-insensitivity and merging AUMID-only Dock pin with exe+AUMID entry.
        var terminalExe = @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.22\WindowsTerminal.exe";
        var aumidGroups = LauncherIdentityRules.Group(
        [
            new LauncherIdentityInput(null, "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, "shell:AppsFolder\\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, "终端"),
            new LauncherIdentityInput(null, "microsoft.windowsterminal_8wekyb3d8bbwe!app", null, "shell:AppsFolder\\microsoft.windowsterminal_8wekyb3d8bbwe!app", null, "Windows Terminal"),
            new LauncherIdentityInput(terminalExe, "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", null, terminalExe, null, "终端")
        ], item => item);
        Check(aumidGroups.Count == 1 && aumidGroups[0].Count == 3,
            $"大小写不同的 AUMID 及同时含 exe+AUMID 的同应用项应合并为 1 项，实际 {aumidGroups.Count} 项");

        // 3. Squirrel / Electron Update.exe --processStart vs app-<version>\App.exe.
        var updateExe = @"C:\Users\demo\AppData\Local\Discord\Update.exe";
        var versionedExe = @"C:\Users\demo\AppData\Local\Discord\app-1.0.9165\Discord.exe";
        var nextVersionExe = @"C:\Users\demo\AppData\Local\Discord\app-1.0.9166\Discord.exe";
        var squirrelGroups = LauncherIdentityRules.Group(
        [
            new LauncherIdentityInput(updateExe, null, null, updateExe, "--processStart Discord.exe", "Discord"),
            new LauncherIdentityInput(versionedExe, null, null, versionedExe, null, "Discord"),
            new LauncherIdentityInput(nextVersionExe, null, null, nextVersionExe, null, "Discord"),
            new LauncherIdentityInput(updateExe, null, null, updateExe, "--processStart Discord.exe --process-start-args=\"--multi-instance\"", "Discord 多开")
        ], item => item);
        Check(squirrelGroups.Count == 2 && squirrelGroups[0].Count == 3 && squirrelGroups[1].Count == 1,
            $"Squirrel Update.exe 与同目录版本化 exe 应合并为 1 项，带额外启动参数的变体应独立保留，实际 {squirrelGroups.Count} 项");

        // 4. Order-independent bridge merging when an empty-arg entry links an exe-name Dock pin and a flagged shortcut.
        var appExe = @"D:\App\Foo\foo.exe";
        var bridgeGroups = LauncherIdentityRules.Group(
        [
            new LauncherIdentityInput(appExe, null, null, appExe, "--brand-foo", "福应用"),
            new LauncherIdentityInput(appExe, null, null, appExe, null, "foo"),
            new LauncherIdentityInput(appExe, null, null, appExe, null, "福应用")
        ], item => item);
        Check(bridgeGroups.Count == 1 && bridgeGroups[0].Count == 3,
            $"三项可传递关联的同应用入口无论先后顺序都应合并为 1 项，实际 {bridgeGroups.Count} 项");
    }

    private static void TestFindLaunchVariantFamilies()
    {
        var exeTarget = "exe:C:\\TOOLS\\RUNCMDU.EXE";
        var rows = new (string RowKey, string TargetKey, string? Folder, bool HasArguments)[]
        {
            ("r1", exeTarget, "smartmontools", true),
            ("r2", exeTarget, "smartmontools", true),
            ("r3", exeTarget, "smartmontools", true),
            ("r4", "exe:C:\\TOOLS\\TWO.EXE", "smartmontools", true),
            ("r5", "exe:C:\\TOOLS\\TWO.EXE", "smartmontools", true),
            ("r6", "exe:C:\\TOOLS\\SPLIT.EXE", "folderA", true),
            ("r7", "exe:C:\\TOOLS\\SPLIT.EXE", "folderB", true),
            ("r8", "exe:C:\\TOOLS\\SPLIT.EXE", "folderC", true)
        };

        var result = LauncherIdentityRules.FindLaunchVariantFamilies(rows);
        Check(result.SetEquals(["r1", "r2", "r3"]), "同 exe 同文件夹达到 3 个带参数项应命中，不足 3 项或分散目录不应命中");
    }

    private static void TestReadabilityMatrix()
    {
        var colors = new[] { "#D8F3FF", "#18222F", "#FFFFFF", "#000000", "#808080" };
        var opacities = new[] { 0.05d, 0.12d, 0.30d, 0.46d, 0.66d, 0.96d };
        var black = new ColorContrastRules.SrgbColor(0d, 0d, 0d, 1d);
        var white = new ColorContrastRules.SrgbColor(1d, 1d, 1d, 1d);

        foreach (var color in colors)
        {
            var surface = ColorContrastRules.ParseHex(color);
            foreach (var requested in opacities)
            {
                var result = LauncherReadabilityRules.Resolve(color, requested);
                Check(result.SurfaceOpacity >= requested - 1e-9,
                    $"{color}@{requested} 的解析不透明度 {result.SurfaceOpacity} 不应低于请求值");
                if (result.SurfaceOpacity < 1d - 1e-9)
                {
                    var ink = ColorContrastRules.ParseHex(
                        result.DarkInk ? LauncherReadabilityRules.DarkInkColor : LauncherReadabilityRules.LightInkColor);
                    var layer = surface with { A = result.SurfaceOpacity };
                    var overBlack = ColorContrastRules.CompositeOver(layer, black);
                    var overWhite = ColorContrastRules.CompositeOver(layer, white);
                    Check(ColorContrastRules.ContrastRatio(ink, overBlack) >= LauncherReadabilityRules.MinimumContrast
                        && ColorContrastRules.ContrastRatio(ink, overWhite) >= LauncherReadabilityRules.MinimumContrast,
                        $"{color}@{requested} 解析后在纯黑与纯白底上对比度均应达到 4.5:1");
                }
            }
        }

        var iceBlue = LauncherReadabilityRules.Resolve("#D8F3FF", 0.12d);
        Check(iceBlue.DarkInk && iceBlue.SurfaceOpacity is >= 0.55d and <= 0.70d,
            $"#D8F3FF @ 0.12 应使用深色文字且不透明度落在 [0.55, 0.70]，实际 {iceBlue.SurfaceOpacity:F2}");
    }

    private static void TestAppearancePreservesIceBlueStyle()
    {
        var appearance = new LauncherAppearanceState { FollowCardLook = true };
        var lightIceStyle = new DesktopStyleState
        {
            Glass = GlassMode.Light,
            TextInk = TextInk.White,
            GlassDensity = 0.05d
        };
        var (iceGlass, iceReadability) = appearance.ResolveReadableGlass(lightIceStyle);
        Check(iceReadability.DarkInk && iceGlass.Surface.EndsWith("D8F3FF", StringComparison.OrdinalIgnoreCase),
            $"浅色冰蓝风格下总览卡应保持冰蓝底色而非切为深色，实际 Surface={iceGlass.Surface}, DarkInk={iceReadability.DarkInk}");
        Check(iceReadability.SurfaceOpacity is >= 0.55d and <= 0.70d,
            $"冰蓝磨砂不透明度应保证纯黑背景也达到 4.5:1 对比度，实际 {iceReadability.SurfaceOpacity:F2}");

        var darkStyle = new DesktopStyleState { Glass = GlassMode.Dark };
        var (darkGlass, darkReadability) = appearance.ResolveReadableGlass(darkStyle);
        Check(!darkReadability.DarkInk && darkGlass.Surface.EndsWith("18222F", StringComparison.OrdinalIgnoreCase),
            "仅在桌面整体为深色玻璃模式时总览卡才使用深色底与白字");
    }

    private static void TestFavoritePreferencesAndFileSize()
    {
        var prefs = new LauncherPreferencesState
        {
            FavoriteMode = (LauncherFavoriteMode)99,
            BackdropMode = (LauncherBackdropMode)77,
            FavoriteKeys = ["  ", "app:one", "app:one", "app:two"]
        };
        prefs.Normalize();
        Check(prefs.FavoriteMode == LauncherFavoriteMode.FollowDock, "无效星标模式应归一化为跟随 Dock");
        Check(prefs.BackdropMode == LauncherBackdropMode.LiveWindow, "无效背景模式应归一化为实时透视");
        Check(prefs.FavoriteKeys.SequenceEqual(["app:one", "app:two"]), "独立收藏键应去空去重");
        Check(prefs.IsIndependentFavorite(["other", "app:two"]), "多键命中其一应视为已收藏");
        Check(!prefs.ToggleFavoriteKey("app:one"), "再次切换已有收藏键应移除并返回 false");
        Check(!prefs.IsIndependentFavorite(["app:one"]), "移除后不应再命中收藏");
        Check(prefs.ToggleFavoriteKey("app:three"), "切换新收藏键应加入并返回 true");
        Check(prefs.IsIndependentFavorite(["app:three"]), "加入后应命中收藏");

        prefs.FavoriteKeys = ["a", "offline", "b", "alias-a", "c"];
        string[][] apps = [["c"], ["a", "alias-a"], ["unstarred"], ["b"]];
        string[] Order() => prefs.OrderedFavorites(apps, keys => keys).Select(keys => keys[0]).ToArray();
        Check(Order().SequenceEqual(["a", "b", "c"]), "固定应用应按收藏顺序显示，合并入口只显示一次");
        Check(prefs.MoveFavorite(apps[1], apps[0]) && Order().SequenceEqual(["b", "c", "a"]),
            "向后拖动应移到目标位置");
        Check(prefs.MoveFavorite(apps[1], apps[3]) && Order().SequenceEqual(["a", "b", "c"]),
            "向前拖动应移到目标位置");
        Check(!prefs.MoveFavorite(["a"], ["a"]) && !prefs.MoveFavorite(["b"], ["missing"])
            && prefs.FavoriteKeys.Count == 5 && prefs.FavoriteKeys.Contains("offline"),
            "无效拖放不应改变顺序或丢弃暂不可用的收藏");
        Check(Order().SequenceEqual(["a", "b", "c"]) && !prefs.ToggleFavoriteKey("a", apps[1])
            && !prefs.IsIndependentFavorite(["alias-a"]), "取消固定应同时移除合并入口");
        prefs.FavoriteKeys = Enumerable.Range(0, LauncherPreferencesState.MaxFavoriteKeys).Select(i => i.ToString()).ToList();
        Check(!prefs.ToggleFavoriteKey("overflow") && prefs.FavoriteKeys[0] == "0",
            "收藏满时不能挤掉用户排在首位的应用");

        // UniformToFill wallpaper crop: 1920x1080 wallpaper on 1920x1080 monitor -> 1:1 crop.
        var exactCrop = LauncherBackdropRules.ComputeWallpaperCrop(1920, 1080, 0, 0, 1920, 1080, 460, 220, 1000, 640);
        Check(exactCrop == new WallpaperCropRect(460, 220, 1000, 640),
            $"同分辨率壁纸裁切应 1:1 对应面板坐标，实际 {exactCrop}");
        // Negative-coordinate secondary monitor with 3840x2160 wallpaper on 1920x1080 screen -> 2x coordinates.
        var hiDpiCrop = LauncherBackdropRules.ComputeWallpaperCrop(3840, 2160, -1920, 0, 1920, 1080, -1420, 200, 920, 600);
        Check(hiDpiCrop == new WallpaperCropRect(1000, 400, 1840, 1200),
            $"负坐标副屏 4K 壁纸裁切应按比例换算，实际 {hiDpiCrop}");
        Check(LauncherBackdropRules.ComputeWallpaperCrop(0, 1080, 0, 0, 1920, 1080, 0, 0, 500, 400) is null,
            "无效图像尺寸应返回 null");

        Check(LauncherFileCategoryRules.FormatFileSize(0) == "0 B", "0 字节格式");
        Check(LauncherFileCategoryRules.FormatFileSize(1536) == "1.5 KB", "KB 格式");
        Check(LauncherFileCategoryRules.FormatFileSize(2 * 1024 * 1024) == "2 MB", "MB 格式");
        Check(LauncherFileCategoryRules.FormatFileSize((long)(1.25 * 1024 * 1024 * 1024)) == "1.25 GB", "GB 格式");
    }

    private static void TestPinCopy()
    {
        var source = new DockPinnedApp
        {
            DisplayName = "测试",
            ExecutablePath = @"C:\App\test.exe",
            AppUserModelId = "Test.App",
            TargetPath = @"C:\Target",
            Arguments = "--arg",
            WorkingDirectory = @"C:\Work",
            IconFile = "icon.png"
        };
        var clone = DockPinRules.Copy(source);
        Check(!ReferenceEquals(source, clone)
            && clone.DisplayName == source.DisplayName
            && clone.ExecutablePath == source.ExecutablePath
            && clone.AppUserModelId == source.AppUserModelId
            && clone.TargetPath == source.TargetPath
            && clone.Arguments == source.Arguments
            && clone.WorkingDirectory == source.WorkingDirectory
            && clone.IconFile == source.IconFile,
            "DockPinRules.Copy 应生成独立实例并复制全部属性");
    }

    private static void TestElevationRules()
    {
        var win32Pin = new DockPinnedApp
        {
            DisplayName = "终端工具",
            ExecutablePath = @"C:\Tools\demo.exe",
            AppUserModelId = "Vendor.Demo"
        };
        Check(LauncherElevationRules.ResolveElevatedTargetPath(TopBarSearchItemKind.App, win32Pin, win32Pin.ExecutablePath)
            == @"C:\Tools\demo.exe",
            "带本地 Win32 可执行路径的应用（含 AUMID）应支持以管理员身份运行");

        var pureUwpPin = new DockPinnedApp
        {
            DisplayName = "计算器",
            AppUserModelId = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"
        };
        Check(!LauncherElevationRules.CanRunAsAdministrator(
            TopBarSearchItemKind.App, pureUwpPin, @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            "无本地可执行路径的纯商店应用不应显示以管理员身份运行");
        Check(!LauncherElevationRules.CanRunAsAdministrator(
            TopBarSearchItemKind.App, pureUwpPin, @"C:\Tools\fallback.exe"),
            "有 DockPinnedApp 但缺少 TargetPath/ExecutablePath 时不得回退到候选路径提权");

        var protectedPackagePin = new DockPinnedApp
        {
            DisplayName = "受保护应用",
            ExecutablePath = @"C:\Program Files\WindowsApps\Vendor.App_1.0\app.exe"
        };
        Check(!LauncherElevationRules.CanRunAsAdministrator(
            TopBarSearchItemKind.App, protectedPackagePin, protectedPackagePin.ExecutablePath),
            "受保护的 WindowsApps 包目录二进制不应显示以管理员身份运行");
        Check(!LauncherElevationRules.SupportsRunAs(@"D:\WindowsApps\Vendor.App_1.0\app.exe"),
            "其他盘符下的受保护 WindowsApps 包目录也不应支持直接 runas");

        Check(LauncherElevationRules.SupportsRunAs(@"C:\Users\demo\AppData\Local\Microsoft\WindowsApps\wt.exe"),
            "用户级 Microsoft\\WindowsApps 应用执行别名（如 wt.exe）应支持以管理员身份运行");

        var frameHostPin = new DockPinnedApp
        {
            DisplayName = "宿主",
            ExecutablePath = @"C:\Windows\System32\ApplicationFrameHost.exe"
        };
        Check(!LauncherElevationRules.CanRunAsAdministrator(
            TopBarSearchItemKind.App, frameHostPin, frameHostPin.ExecutablePath),
            "ApplicationFrameHost.exe 不应显示以管理员身份运行");

        foreach (var path in new[]
        {
            @"C:\Tools\tool.exe",
            @"C:\Tools\legacy.com",
            @"C:\Tools\build.bat",
            @"C:\Tools\deploy.cmd",
            @"C:\Windows\System32\services.msc",
            @"C:\Tools\setup.msi",
            @"C:\Tools\shortcut.lnk"
        })
        {
            Check(LauncherElevationRules.CanRunAsAdministrator(TopBarSearchItemKind.File, null, path),
                $"可执行文件/脚本/快捷方式应支持以管理员身份运行：{path}");
        }

        foreach (var path in new[]
        {
            @"C:\Docs\notes.txt",
            @"C:\Docs\report.pdf",
            @"C:\Desktop\steam.url",
            @"C:\Desktop\app.appref-ms",
            @"shell:MyComputerFolder",
            @"relative\tool.exe",
            @"C:\Tools\folder\"
        })
        {
            Check(!LauncherElevationRules.CanRunAsAdministrator(TopBarSearchItemKind.File, null, path),
                $"普通文件、链接或非本地路径不应支持以管理员身份运行：{path}");
        }

        Check(!LauncherElevationRules.CanRunAsAdministrator(TopBarSearchItemKind.Folder, null, @"C:\Tools\fake.exe"),
            "文件夹即使名称以 .exe 结尾也不应显示以管理员身份运行");

        var pathPinBatch = new DockPinnedApp { DisplayName = "批处理", TargetPath = @"C:\Tools\run.bat" };
        Check(LauncherElevationRules.ResolveElevatedTargetPath(TopBarSearchItemKind.File, pathPinBatch, pathPinBatch.TargetPath)
            == @"C:\Tools\run.bat",
            "指向可执行脚本的路径固定项应支持以管理员身份运行");

        var pathPinDoc = new DockPinnedApp { DisplayName = "文档", TargetPath = @"C:\Docs\readme.md" };
        Check(!LauncherElevationRules.CanRunAsAdministrator(TopBarSearchItemKind.File, pathPinDoc, pathPinDoc.TargetPath),
            "指向普通文档的路径固定项不应支持以管理员身份运行");

        Check(LauncherElevationRules.IsUacCancelled(1223), "Win32 ERROR_CANCELLED (1223) 应识别为用户取消 UAC");
        Check(!LauncherElevationRules.IsUacCancelled(5) && !LauncherElevationRules.IsUacCancelled(0),
            "其他错误码不应误判为取消 UAC");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

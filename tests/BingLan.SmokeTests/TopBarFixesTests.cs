using System.Xml.Linq;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

public static class TopBarFixesTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestOfflineNetworkGlyphAndAlignment();
        TestCpuSamplingDeltaUnderflowAndPdhFallback();
        TestChineseImeLcidsAndCapsLockTransitions();
    }

    private static void TestOfflineNetworkGlyphAndAlignment()
    {
        Assert(TopBarModuleRules.NetworkOfflineGlyph == "\uF384",
            "断网图标应使用满高居中的 NetworkOffline（U+F384）");
        Assert(TopBarModuleRules.NetworkOfflineGlyph != "\uE871",
            "断网图标不应再使用右下角角标 U+E871");

        var repoRoot = FindRepoRoot();
        var topBarCs = string.Concat(Directory
            .EnumerateFiles(Path.Combine(repoRoot, "src", "BingLan.App", "Windows"), "TopBarWindow*.cs")
            .Select(File.ReadAllText));
        Assert(!topBarCs.Contains(@"\uE871", StringComparison.OrdinalIgnoreCase),
            "顶栏代码不应残留偏移的 U+E871 断网字形");
        Assert(topBarCs.Contains("TopBarModuleRules.NetworkOfflineGlyph", StringComparison.Ordinal)
            || topBarCs.Contains(@"\uF384", StringComparison.OrdinalIgnoreCase),
            "顶栏代码应引用 NetworkOffline（U+F384）字形");

        var topBarXaml = XDocument.Load(Path.Combine(repoRoot, "src", "BingLan.App", "Windows", "TopBarWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var rightModules = topBarXaml.Descendants().FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "RightModules");
        var leftModules = topBarXaml.Descendants().FirstOrDefault(e => (string?)e.Attribute(x + "Name") == "LeftModules");
        Assert(rightModules is not null && leftModules is not null, "TopBarWindow.xaml 应包含 LeftModules 与 RightModules");
        Assert((string?)rightModules!.Attribute("VerticalAlignment") == (string?)leftModules!.Attribute("VerticalAlignment")
            && (string?)rightModules.Attribute("VerticalAlignment") == "Stretch",
            "LeftModules 与 RightModules 应统一 VerticalAlignment=\"Stretch\" 以保持居中一致并保留整条高度命中");
    }

    private static void TestCpuSamplingDeltaUnderflowAndPdhFallback()
    {
        // 网速只算物理网卡：代理 TUN、VPN、Hyper-V 的虚拟网卡与物理网卡走的是同一份流量。
        (string Name, bool? Physical)[] mixed = [("WLAN", true), ("Clash TUN", false), ("vEthernet", false)];
        Assert(PerformanceSamplingRules.SelectThroughputAdapters(mixed, adapter => adapter.Physical)
                .Select(adapter => adapter.Name).SequenceEqual(["WLAN"]),
            "有物理网卡时只统计物理网卡，避免虚拟网卡重复计入");
        (string Name, bool? Physical)[] virtualOnly = [("VM 网卡", false), ("未知", null)];
        Assert(PerformanceSamplingRules.SelectThroughputAdapters(virtualOnly, adapter => adapter.Physical).Count == 2,
            "没有可确认的物理网卡时统计全部网卡，不让网速一直显示 0");

        // 网速按网卡分别求差：网卡增减、断开后恢复、单次读取失败都不能把历史流量算成当前网速。
        var before = new Dictionary<string, (long Sent, long Received)> { ["wlan"] = (1_000, 5_000) };
        var after = new Dictionary<string, (long Sent, long Received)> { ["wlan"] = (1_300, 5_900), ["eth"] = (9_000_000, 9_000_000) };
        Assert(PerformanceSamplingRules.SumAdapterDeltas(before, after) == (300L, 900L),
            "新出现的网卡本次不计入，只算前后都读到的网卡");
        Assert(PerformanceSamplingRules.SumAdapterDeltas(new Dictionary<string, (long, long)>(), after) == (0L, 0L),
            "全部网卡断开后恢复的第一次采样应为 0，不能把累计流量当成网速");
        var reset = new Dictionary<string, (long Sent, long Received)> { ["wlan"] = (10, 20) };
        Assert(PerformanceSamplingRules.SumAdapterDeltas(before, reset) == (0L, 0L), "计数器回绕或重置时不计入");

        // Normal GetSystemTimes delta: kernel includes idle; idle=750, kernel=900, user=100 => total=1000 => 25%.
        var normal = PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(
            1_000, 1_200, 300,
            1_750, 2_100, 400);
        Assert(Math.Abs(normal - 25d) < 0.0001d, $"正常 GetSystemTimes 差值应为 25%，实际 {normal}");

        // Zero total delta => 0%.
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(100, 200, 50, 100, 200, 50) == 0d,
            "零时间差应返回 0%");

        // Full load (idle delta == 0) => 100%.
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(100, 200, 50, 100, 260, 90) == 100d,
            "空闲增量为 0 时应返回 100%");

        // Full idle (idle delta == total delta) => 0%.
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(100, 200, 50, 200, 300, 50) == 0d,
            "全空闲应返回 0%");

        // Idle exceeds total due to cross-core clock skew => clamped to 0%.
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(100, 200, 50, 250, 300, 50) == 0d,
            "idle 增量大于总量时应返回 0%");

        // Unsigned counter underflow guards.
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(500, 800, 200, 400, 900, 250) == 0d,
            "idle 回退不应无符号下溢");
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(500, 800, 200, 550, 700, 250) == 0d,
            "kernel 回退不应无符号下溢");
        Assert(PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(500, 800, 200, 550, 900, 150) == 0d,
            "user 回退不应无符号下溢");

        // Large deltas whose sum would overflow ulong must still compute accurately in double.
        var hugeHalf = PerformanceSamplingRules.ComputeCpuPercentFromSystemTimes(
            0, 0, 0,
            (ulong)1 << 63, (ulong)1 << 63, (ulong)1 << 63);
        Assert(Math.Abs(hugeHalf - 50d) < 0.0001d, $"超大无符号增量不应溢出：实际 {hugeHalf}");

        // PDH primary reading vs fallback resolution & clamping.
        Assert(Math.Abs(PerformanceSamplingRules.ResolveCpuPercent(25.29d, 38.97d) - 25.29d) < 0.0001d,
            "PDH 读数有效时应优先采用 % Processor Time");
        Assert(PerformanceSamplingRules.ResolveCpuPercent(135.31d, 34.43d) == 34.43d
            && PerformanceSamplingRules.ResolveCpuPercent(135.47d, 21.16d) == 21.16d,
            "PDH 读数超过 100% 时应跟随当次系统时间采样");
        Assert(PerformanceSamplingRules.ResolveCpuPercent(-4.2d, 40d) == 40d,
            "负 PDH 读数应回退到系统时间采样");
        Assert(PerformanceSamplingRules.ResolveCpuPercent(0d, 40d) == 0d
            && PerformanceSamplingRules.ResolveCpuPercent(100d, 40d) == 100d,
            "有效的空闲和满载读数应保留");
        Assert(Math.Abs(PerformanceSamplingRules.ResolveCpuPercent(null, 38.97d) - 38.97d) < 0.0001d,
            "PDH 不可用时应平滑回退 GetSystemTimes");
        Assert(Math.Abs(PerformanceSamplingRules.ResolveCpuPercent(double.NaN, 31.5d) - 31.5d) < 0.0001d,
            "PDH 为 NaN 时应回退 GetSystemTimes");
        Assert(Math.Abs(PerformanceSamplingRules.ResolveCpuPercent(double.PositiveInfinity, 22d) - 22d) < 0.0001d,
            "PDH 为 Infinity 时应回退 GetSystemTimes");
        Assert(PerformanceSamplingRules.ResolveCpuPercent(null, 140d) == 100d
            && PerformanceSamplingRules.ResolveCpuPercent(null, -5d) == 0d,
            "回退值也应钳制到 0..100");
    }

    private static void TestChineseImeLcidsAndCapsLockTransitions()
    {
        // All 5 Chinese IME LCIDs: Simplified (0x0804 zh-CN, 0x1004 zh-SG) -> "中";
        // Traditional (0x0404 zh-TW, 0x0C04 zh-HK, 0x1404 zh-MO) -> "繁".
        var simplifiedLayouts = new nint[]
        {
            0x08040804,
            unchecked((nint)0xFFFFFFFFE0200804L),
            0x10041004,
            unchecked((nint)0xFFFFFFFFE0201004L)
        };
        foreach (var layout in simplifiedLayouts)
        {
            Assert(TopBarModuleRules.IsChineseImeLayout(layout), $"简中 HKL 0x{unchecked((uint)layout):X8} 应识别为中文 IME");
            Assert(TopBarModuleRules.DescribeInputMethod(layout, 0x0409, capsLock: false) == "中",
                $"简中 HKL 0x{unchecked((uint)layout):X8} 本地模式应显示中");
            Assert(TopBarModuleRules.DescribeInputMethod(layout, 0x0000, capsLock: false) == "英",
                $"简中 HKL 0x{unchecked((uint)layout):X8} 英文模式应显示英");
            Assert(TopBarModuleRules.DescribeInputMethod(layout, null, capsLock: true) == "英",
                $"简中 HKL 0x{unchecked((uint)layout):X8} 开启 CapsLock 且无转换模式时应显示英");
            Assert(TopBarModuleRules.IsInputMethodModeKnown(layout, null, capsLock: true),
                $"简中 HKL 0x{unchecked((uint)layout):X8} 开启 CapsLock 时模式应视为已知");
            Assert(!TopBarModuleRules.IsInputMethodModeKnown(layout, null, capsLock: false),
                $"简中 HKL 0x{unchecked((uint)layout):X8} 未开启 CapsLock 且无转换模式时模式应为未知");
        }

        var traditionalLayouts = new nint[]
        {
            0x04040404,
            unchecked((nint)0xFFFFFFFFE0080404L),
            0x0C040C04,
            unchecked((nint)0xFFFFFFFFE0080C04L),
            0x14041404,
            unchecked((nint)0xFFFFFFFFE0081404L)
        };
        foreach (var layout in traditionalLayouts)
        {
            Assert(TopBarModuleRules.IsChineseImeLayout(layout), $"繁中 HKL 0x{unchecked((uint)layout):X8} 应识别为中文 IME");
            Assert(TopBarModuleRules.DescribeInputMethod(layout, 0x0401, capsLock: false) == "繁",
                $"繁中 HKL 0x{unchecked((uint)layout):X8} 本地模式应显示繁");
            Assert(TopBarModuleRules.DescribeInputMethod(layout, 0x0000, capsLock: false) == "英",
                $"繁中 HKL 0x{unchecked((uint)layout):X8} 英文模式应显示英");
            Assert(TopBarModuleRules.DescribeInputMethod(layout, null, capsLock: true) == "英",
                $"繁中 HKL 0x{unchecked((uint)layout):X8} 开启 CapsLock 且无转换模式时应显示英");
            Assert(TopBarModuleRules.IsInputMethodModeKnown(layout, null, capsLock: true),
                $"繁中 HKL 0x{unchecked((uint)layout):X8} 开启 CapsLock 时模式应视为已知");
        }

        // Plain layouts and non-Chinese IMEs are unaffected by CapsLock override.
        Assert(!TopBarModuleRules.IsChineseImeLayout(0), "空布局不是中文 IME");
        Assert(!TopBarModuleRules.IsChineseImeLayout(0x00000804), "高字为 0 的纯布局不视为中文 IME");
        Assert(!TopBarModuleRules.IsChineseImeLayout(0x04090409), "英语键盘不是中文 IME");
        Assert(!TopBarModuleRules.IsChineseImeLayout(unchecked((nint)0xFFFFFFFFE0010411L)), "日语 IME 不是中文 IME");
        Assert(!TopBarModuleRules.IsInputMethodModeKnown(0x04090409, null, capsLock: true),
            "非中文布局在无转换模式时不受 CapsLock 中文覆盖规则影响");

        // State machine: "中" -> CapsLock ON (conversionMode == null) -> "英" -> CapsLock OFF (conversionMode == null) -> "中".
        const nint cnLayout = 0x08040804;
        var state = TopBarModuleRules.ResolveInputMethodState(default, cnLayout, 0x0409, capsLock: false);
        Assert(state is { Layout: cnLayout, Label: "中", NonCapsLabel: "中", CapsLock: false },
            "初始中文模式应显示中并记录非大写基准");

        var capsOnNull = TopBarModuleRules.ResolveInputMethodState(state, cnLayout, conversionMode: null, capsLock: true);
        Assert(capsOnNull is { Label: "英", NonCapsLabel: "中", CapsLock: true } && capsOnNull != state,
            "中文直接按 CapsLock 且前台未回复转换模式时必须切为英，不能卡在中");

        var capsOffNull = TopBarModuleRules.ResolveInputMethodState(capsOnNull, cnLayout, conversionMode: null, capsLock: false);
        Assert(capsOffNull is { Label: "中", NonCapsLabel: "中", CapsLock: false } && capsOffNull != capsOnNull,
            "关闭 CapsLock 且前台未回复转换模式时应恢复先前的中，不能卡在英或闪成 ZH");

        // Typing timeout while CapsLock stays OFF keeps "中" without flashing "ZH".
        var typingTimeout = TopBarModuleRules.ResolveInputMethodState(capsOffNull, cnLayout, conversionMode: null, capsLock: false);
        Assert(typingTimeout == capsOffNull && typingTimeout.Label == "中",
            "未按 CapsLock 时单次查询超时应保持当前徽标不闪烁 ZH");

        // If IME reports 0x0000 while CapsLock is ON, preserve pre-CapsLock "中" until CapsLock turns OFF.
        var capsOnZero = TopBarModuleRules.ResolveInputMethodState(state, cnLayout, conversionMode: 0x0000, capsLock: true);
        Assert(capsOnZero is { Label: "英", NonCapsLabel: "中", CapsLock: true },
            "CapsLock 开启期间 IME 返回英文位不应覆盖开启前的中状态");
        var capsOffRestored = TopBarModuleRules.ResolveInputMethodState(capsOnZero, cnLayout, conversionMode: null, capsLock: false);
        Assert(capsOffRestored is { Label: "中", CapsLock: false },
            "关闭 CapsLock 后无回复应恢复中");
        var capsOffLiveEnglish = TopBarModuleRules.ResolveInputMethodState(capsOnZero, cnLayout, conversionMode: 0x0000, capsLock: false);
        Assert(capsOffLiveEnglish is { Label: "英", NonCapsLabel: "英", CapsLock: false },
            "关闭 CapsLock 后若实际已切换为小写英文应显示英并更新基准");

        // Lowercase English on Chinese IME -> CapsLock ON (null) -> CapsLock OFF (null) restores "英".
        var enOnCn = TopBarModuleRules.ResolveInputMethodState(default, cnLayout, 0x0000, capsLock: false);
        var enCapsOn = TopBarModuleRules.ResolveInputMethodState(enOnCn, cnLayout, null, capsLock: true);
        var enCapsOff = TopBarModuleRules.ResolveInputMethodState(enCapsOn, cnLayout, null, capsLock: false);
        Assert(enCapsOn.Label == "英" && enCapsOff is { Label: "英", NonCapsLabel: "英", CapsLock: false },
            "中文输入法小写英文模式切换 CapsLock 开关应保持英");

        // Hong Kong Traditional (0x0C04) & Singapore Simplified (0x1004) transitions with null conversionMode.
        const nint hkLayout = 0x0C040C04;
        var hkNative = TopBarModuleRules.ResolveInputMethodState(default, hkLayout, 0x0401, capsLock: false);
        var hkCapsOn = TopBarModuleRules.ResolveInputMethodState(hkNative, hkLayout, null, capsLock: true);
        var hkCapsOff = TopBarModuleRules.ResolveInputMethodState(hkCapsOn, hkLayout, null, capsLock: false);
        Assert(hkNative.Label == "繁" && hkCapsOn.Label == "英" && hkCapsOff.Label == "繁",
            "繁中（香港 0x0C04）CapsLock 开关在无转换模式时应在繁与英间正确切换");

        const nint sgLayout = 0x10041004;
        var sgNative = TopBarModuleRules.ResolveInputMethodState(default, sgLayout, 0x0409, capsLock: false);
        var sgCapsOn = TopBarModuleRules.ResolveInputMethodState(sgNative, sgLayout, null, capsLock: true);
        var sgCapsOff = TopBarModuleRules.ResolveInputMethodState(sgCapsOn, sgLayout, null, capsLock: false);
        Assert(sgNative.Label == "中" && sgCapsOn.Label == "英" && sgCapsOff.Label == "中",
            "简中（新加坡 0x1004）CapsLock 开关在无转换模式时应在中与英间正确切换");

        // Startup with unknown conversionMode: "ZH" -> CapsLock ON ("英") -> CapsLock OFF ("ZH", never stuck on "英").
        var unknownStart = TopBarModuleRules.ResolveInputMethodState(default, cnLayout, null, capsLock: false);
        var unknownCapsOn = TopBarModuleRules.ResolveInputMethodState(unknownStart, cnLayout, null, capsLock: true);
        var unknownCapsOff = TopBarModuleRules.ResolveInputMethodState(unknownCapsOn, cnLayout, null, capsLock: false);
        Assert(unknownStart.Label == "ZH" && unknownCapsOn.Label == "英" && unknownCapsOff.Label == "ZH",
            "从未收到转换模式时关闭 CapsLock 应回到 ZH 而非永久卡在英");

        // Switching to English keyboard layout while CapsLock is ON resets state cleanly.
        var switchedToEn = TopBarModuleRules.ResolveInputMethodState(capsOnNull, 0x04090409, null, capsLock: true);
        Assert(switchedToEn is { Layout: 0x04090409, Label: "EN", NonCapsLabel: "EN", CapsLock: true },
            "CapsLock 开启时切到英文键盘应显示 EN 并重置状态");
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "BingLan.slnx")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new InvalidOperationException($"无法从 {AppContext.BaseDirectory} 向上定位仓库根目录");
    }
}

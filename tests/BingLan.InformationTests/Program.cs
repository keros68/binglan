using System.Windows.Threading;
using static BingLan.InformationTests.TestSupport;

namespace BingLan.InformationTests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var failures = new List<string>();
        AppContext.SetSwitch(BingLan.App.App.SuppressCoordinatorStartupSwitch, true);
        var app = new BingLan.App.App();
        app.InitializeComponent();

        Run("时间格式 12/24 小时与边界", CoreLogicTests.TimeFormatting, failures);
        Run("日期与星期格式", CoreLogicTests.DateFormatting, failures);
        Run("问候时段与边界", CoreLogicTests.GreetingPeriods, failures);
        Run("问候称呼处理", CoreLogicTests.GreetingWithName, failures);
        Run("采样间隔规则", CoreLogicTests.SamplingIntervals, failures);
        Run("百分比截断规则", CoreLogicTests.PercentClamping, failures);
        Run("吞吐计算规则", CoreLogicTests.ThroughputRules, failures);
        Run("速率格式化", CoreLogicTests.RateFormatting, failures);
        Run("天气城市与坐标守卫", CoreLogicTests.WeatherCityGuard, failures);
        Run("主题携带频谱不透明度", CoreLogicTests.ThemeCarriesSpectrumOpacity, failures);

        Run("天气成功解析（离线桩）", WeatherOfflineTests.SuccessParse, failures);
        Run("天气超时（离线桩）", WeatherOfflineTests.TimeoutFailure, failures);
        Run("天气错误响应（离线桩）", WeatherOfflineTests.ErrorResponse, failures);
        Run("天气缓存回退（离线桩）", WeatherOfflineTests.CacheFallback, failures);
        Run("切换城市不复用旧缓存", WeatherOfflineTests.LocationChangeDropsOldCache, failures);
        Run("天气退避序列", WeatherOfflineTests.BackoffSchedule, failures);
        Run("退避阻止快速重试", WeatherOfflineTests.BackoffBlocksRapidRetry, failures);
        Run("空城市不发起请求", WeatherOfflineTests.EmptyCitySkipsNetwork, failures);
        Run("天气请求 URL 结构", WeatherOfflineTests.RequestUrlShape, failures);
        Run("天气代码映射", WeatherOfflineTests.WeatherCodeMapping, failures);
        Run("天气非法 JSON（离线桩）", WeatherOfflineTests.MalformedJson, failures);

        Run("城市搜索成功解析与请求结构", CitySearchTests.SuccessParseAndUrl, failures);
        Run("城市搜索短关键词不联网", CitySearchTests.ShortQuerySkipsNetwork, failures);
        Run("城市搜索空结果", CitySearchTests.EmptyResults, failures);
        Run("城市搜索请求间隔", CitySearchTests.ConsecutiveSearchesAreSpaced, failures);
        Run("城市搜索失败安静回退", CitySearchTests.FailuresAreQuiet, failures);
        Run("城市搜索超时安静回退", CitySearchTests.TimeoutIsQuiet, failures);

        Run("内嵌城市库加载", CityLibraryTests.EmbeddedLibraryLoads, failures);
        Run("城市库搜索排序与同名消歧", CityLibraryTests.SearchRanksAndDisambiguates, failures);
        Run("城市库数量上限与非法输入", CityLibraryTests.SearchLimitsAndRejects, failures);
        Run("城市查找本地优先不联网", CityLibraryTests.LookupPrefersLocalLibrary, failures);
        Run("城市查找本地无匹配转在线", CityLibraryTests.LookupFallsBackOnline, failures);

        Run("性能采样启动、降频、停止与释放", SamplingServiceTests.StartSampleThrottleStopDispose, failures);

        Run("信息组件性能数值常显无需悬停", WidgetWindowTests.MetricsAlwaysVisibleWithoutHover, failures);
        Run("字号缩放覆盖日期、性能标签与天气状态", WidgetWindowTests.FontScaleCoversAllText, failures);
        Run("信息组件默认高度完整显示天气内容", WidgetWindowTests.DefaultHeightShowsWeatherDetails, failures);
        Run("字号缩放时天气卡片按最小高度展示且不改写保存高度", WidgetWindowTests.ScaledWeatherMinHeightKeepsDetailsInsideCard, failures);
        Run("时间卡格子按档位尺寸与卡片大小显示", WidgetWindowTests.TimeTilesTakeGridSizeAndCardScale, failures);
        Run("性能卡复用控件并按采样时刻绘制趋势", WidgetWindowTests.PerformanceTilesReuseVisuals, failures);
        Run("性能与天气卡格子：标准档先保留原有排版，另有小档和大档", WidgetWindowTests.PerformanceAndWeatherTilesKeepTheirOwnLayoutFirst, failures);
        Run("独立信息表面显示与保存位置", WidgetWindowTests.IsolatedSurfaceVisibilityAndPlacement, failures);
        Run("越界隐藏信息组件重新显示时收拢进工作区", WidgetWindowTests.OffScreenHiddenComponentRecoversOnShow, failures);
        Run("独立时间、天气、性能卡跟随组件圆角", WidgetWindowTests.IsolatedCardsFollowComponentCornerRadius, failures);
        Run("时间细线选项与右键锁定", WidgetWindowTests.ClockDividerAndLockMenu, failures);
        Run("天气细线开关与卡片水平居中", WidgetWindowTests.CardDisplayOptionsApply, failures);
        Run("外设电量卡选中后刷新与菜单各自可点", WidgetWindowTests.PeripheralBatteryHeaderActions, failures);
        Run("计时卡右键菜单切换到期浮起与提示音", WidgetWindowTests.FocusCardMenuTogglesAlertSwitches, failures);
        Run("时钟四种排版预设保留自定义设置并响应日期与小时制开关", WidgetWindowTests.ClockLayoutPresetsRespectCustomizationsAndToggles, failures);
        Run("裸文字表面白色默认与对比度阴影", WidgetWindowTests.NakedTextContrastDefaults, failures);
        Run("信息组件天气成功管线", WidgetWindowTests.WeatherPipelineUpdatesWindow, failures);
        Run("信息组件天气失败状态", WidgetWindowTests.WeatherFailureShowsStatus, failures);
        Run("天气失败后按退避自动重试", WidgetWindowTests.WeatherRetriesAfterBackoffWithoutManualRefresh, failures);
        Run("信息组件城市设置入口", WidgetWindowTests.CitySettingsEntryRaisesRequest, failures);
        Run("单组件卡片只刷新自己显示的内容", WidgetWindowTests.IsolatedCardsOnlyRefreshWhatTheyShow, failures);
        Run("独立时间/问候/天气卡片不订阅 1Hz 性能采样", WidgetWindowTests.TimeDateAndGreetingDoNotSubscribe1HzSampler, failures);
        Run("切换城市忽略旧天气返回", WidgetWindowTests.CityChangeIgnoresStaleWeather, failures);
        Run("统一设置搜索选择与保存", SettingsWindowTests.SearchSelectAndSave, failures);
        Run("三套布局预设与组件开关可应用", SettingsWindowTests.ApplyPresetAndComponents, failures);
        Run("统一设置卡片尺寸应用到已显示窗口", SettingsWindowTests.ComponentSizeAppliesToShownWindow, failures);
        // 测试通过 Pump 手动驱动消息循环。异步更新按钮与进度通知需要和 Application.Run 相同的调度上下文。
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        Run("安装版通用页提供安装更新并可取消下载", () => SettingsWindowTests.UpdatePageShowsFoundRelease(isInstalled: true), failures);
        Run("新版启动完成后确认安装", UpdateStartupConfirmationTests.ConfirmsOnlyAfterStartupTaskCompletes, failures);
        Run("新版启动失败时保留恢复副本", UpdateStartupConfirmationTests.FailedStartupDoesNotConfirm, failures);
        Run("免安装版通用页提供 ZIP 更新入口", () => SettingsWindowTests.UpdatePageShowsFoundRelease(isInstalled: false), failures);
        Run("自动检查更新尊重限流冷却并在重置后恢复", AppUpdaterTests.AutoCheckRespectsRateLimitCooldownAndRecoversAfterReset, failures);
        Run("检查与下载未预期异常复位忙状态并通知界面", AppUpdaterTests.UnexpectedExceptionsResetBusyAndNotifyChanged, failures);
        Run("Changed 与异步退出回调抛出时仍复位更新忙状态", AppUpdaterTests.ChangedAndExitAppExceptionsStillResetBusy, failures);
        Run("降级仅得发布页且命中限流时冷却后自动重试补全安装包", AppUpdaterTests.PartialReleaseWithRateLimitedFallbackRetriesInstallerAfterCooldown, failures);
        SynchronizationContext.SetSynchronizationContext(previousContext);
        Run("卸载入口只在安装版显示", SettingsWindowTests.UninstallEntryFollowsInstallation, failures);
        Run("游戏模式自动开关与当前状态分别显示", SettingsWindowTests.GameModeSettings, failures);
        Run("顶端信息条设置页开关与写入", SettingsWindowTests.TopBarSettingsPage, failures);
        Run("无底板推荐效果一键应用并保留自定义文字色", SettingsWindowTests.RecommendedClearLookAppliesAndPreservesCustomInk, failures);

        if (failures.Count > 0)
        {
            Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
            return 1;
        }

        Console.WriteLine("全部信息组件测试通过。");
        return 0;
    }
}

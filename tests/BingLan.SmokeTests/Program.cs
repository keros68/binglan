using BingLan.Core.Desktop;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Taskbar;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;
using BingLan.SmokeTests;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

var failures = new List<string>();
Run("天气城市搜索优先使用 Open-Meteo", CitySearchFallbackTests.PrefersOpenMeteo);
Run("城市搜索服务失败和超时后使用备用服务", CitySearchFallbackTests.FallsBackAfterFailure);
Run("城市搜索接受较慢的备用服务响应", CitySearchFallbackTests.AcceptsSlowFallbackResponse);
Run("城市搜索兼容仅注入 Nominatim 的调用方", CitySearchFallbackTests.UsesInjectedNominatim);
Run("城市搜索两家服务失败提示网络错误", CitySearchFallbackTests.ReportsNetworkFailure);
Run("城市搜索无结果回退与提示", CitySearchFallbackTests.FallsBackAfterNoMatch);
Run("城市搜索响应用户取消", CitySearchFallbackTests.CancelsOnUserRequest);
Run("城市搜索在线总时限", CitySearchFallbackTests.EnforcesTotalTimeout);
Run("城市搜索本地命中和短关键词不联网", CitySearchFallbackTests.SkipsNetworkForLocalAndShortQueries);
Run("音频频谱 FFT 分频、静音退落与播放采样率切换", AudioSpectrumTests.Run);
Run("待办编辑、勾选、排序", TestTodo);
Run("空白待办在结束输入后删除", TestRemoveBlank);
Run("待办日期字段、完成时间与周历规则", TestTodoDates);
Run("界面卡顿判定：超时开始、应答结束、只报一次", TestUiStallDetector);
Run("按日同步待办行", TestSyncDayItems);
Run("行程排序、完成与整日替换", TestTodoEvents);
Run("跨日移动待办", TestMoveToDate);
Run("待办日期持久化与官方版本兼容", TestTodoDatePersistence);
Run("行程字段持久化与 v38 迁移", TestTodoEventPersistence);
Run("倒数日排序、标签与今日列表归属", TestTodoCountdown);
Run("倒数日字段持久化与 v39 迁移", TestTodoCountdownPersistence);
Run("待办临期判定、今日排列与关联文件", TestTodoDueSoonAndLinks);
Run("待办截止时间与分钟倒计时", TestTodoDeadlines);
Run("常驻待办与未完成待办跨天保留", TestTodoPersistentAndCarryOver);
Run("待办周报文本", TestTodoWeeklyReport);
Run("待办跨天保留旧配置迁移与自定义时间段导出", TodoFixesTests.Run);
Run("文件盒与总览卡图标大小档位", TestIconSizeLevels);
Run("文件盒图片缩略图的取舍规则", TestFileBoxThumbnailRules);
Run("图片 EXIF 方向换算", TestImageOrientationRules);
if (Environment.GetEnvironmentVariable("BINGLAN_TODO_LEGACY_SAMPLE_PATH") is { Length: > 0 })
{
    Run("真实待办副本日期迁移", TestLegacyTodoSampleMigration);
}
Run("周历农历标注", TestLunarDayText);
Run("顶栏只统计今日待办", TestTopBarTodayCount);
Run("文件映射去重与移除", TestMappings);
Run("桌面项目导入去重、排序与持久化", TestDesktopGrouping);
Run("桌面软件、文件夹和文件安全分类", TestDesktopClassification);
Run("文件盒系统入口、失效判定与重新定位", FileBoxRuleTests.Run);
Run("文件夹收纳盒：跳过规则、排序、上限与不参与整理", FolderViewRulesTests.Run);
Run("分组收纳盒分区显示：新合成默认分区、旧分组保持标签页、拆开清除", FileBoxSectionRulesTests.Run);
Run("未归类桌面收纳盒与设置迁移", UnclaimedDesktopTests.Run);
Run("文件收纳盒向上展开、DPI 几何与保存隔离", FileBoxExpansionTests.Run);
Run("文件收纳盒展开遮挡临时隐藏、优先级防互杀与 DPI 阈值", FileBoxOverlapTests.Run);
Run("位置、尺寸和内容重启保留", TestPersistence);
Run("启动面板外观 v48 迁移与独立设置保存", TestLauncherAppearancePersistence);
Run("启动面板总开关迁移、保存与独立 Dock 偏好", TestLauncherEnabledPersistence);
Run("启动面板分组迁移、多组关联与保存", TestLauncherGroupsPersistence);
Run("启动面板用途分类、维护入口与人工归类保存", TestLauncherAppCategories);
Run("总览卡分类自定义、删除、排序与升级", LauncherCategoryLayoutTests.Run);
Run("快捷方式关联错误兼容条件", ShortcutLaunchRulesTests.Run);
Run("总览卡应用身份合并、变体折叠与可读性下限", LauncherIdentityTests.Run);
Run("总览卡应用隐藏与隐藏系统工具偏好、持久化与主题隐私隔离", LauncherHideTests.RunAll);
Run("启动面板多屏幕尺寸、缩放与竖屏自适应布局", TestLauncherLayoutBounds);
Run("常驻总览卡：默认关闭、升级不开启、本机设置往返与图标裁边", ResidentLauncherTests.RunAll);
Run("卡片按显示器排列记住位置", DisplayLayoutTests.TestPositionPerArrangement);
Run("本机显示器身份、远程会话及工作区投影", DisplayProfileTests.Run);
Run("同分辨率换屏不误用升级前的位置", DisplayProfileTests.LegacySameGeometry);
Run("临时分辨率首次启动后恢复旧版高分屏位置", DisplayProfileTests.LegacyTemporaryResolution);
Run("新屏从最近使用的本地屏幕继承位置", DisplayProfileTests.LastActiveDisplay);
Run("独立桌面在本屏工作区内避让并保留精确位置", DisplayProfileTests.IndependentGather);
Run("隐藏卡片调整尺寸使用所属显示器的缩放比例", DisplayProfileTests.HiddenCardSize);
Run("预留屏幕边缘时调整卡片尺寸保留原位置", DisplayProfileTests.ReservedEdgeSize);
Run("按排列记住的位置保存与 v21 迁移", DisplayLayoutTests.TestPersistenceAndMigration);
Run("隐藏卡片重新显示时按工作区收拢越界位置", DisplayLayoutTests.TestResolveShownBounds);
Run("圆角规则与 v1-v2 状态迁移", TestCornerRadiusMigration);
Run("材质、文字颜色与标题字体规则及 v3-v9 状态迁移", TestAppearanceMigration);
Run("普通便签持久化与 v6-v9 状态迁移", TestNotePersistenceAndMigration);
Run("桌面信息持久化与 v7-v9 状态迁移", TestInformationPersistenceAndMigration);
Run("三套布局与内置组件状态持久化及 v9-v12 迁移", TestDesktopExperiencePersistence);
Run("任务栏兼容性按模式判定", TestTaskbarCompatibility);
Run("完全隐藏任务栏的开启条件、显隐、焦点和恢复记录", TestTaskbarFullHide);
Run("完全隐藏守护异常退出后的有限重启、请求失效和手动复位", TaskbarGuardRecoveryTests.Run);
Run("完全隐藏任务栏的配置迁移与预设隔离", TestTaskbarFullHidePersistence);
Run("任务栏检查点与恢复计划", TestTaskbarRecovery);
Run("任务栏连续失败熔断", TestTaskbarBreaker);
Run("任务栏设置持久化与 v13-v14 迁移", TestTaskbarPersistence);
Run("三种桌面模式编排 Dock 与任务栏", TestDesktopModes);
Run("Dock 与悬浮图标形变动效规格", DockMorphTests.Run);
Run("Dock 智能隐藏的延迟与最大化立即收起", DockSmartHideTests.Run);
Run("Dock 自动移除已卸载应用的固定项", DockUninstalledPinTests.Run);
Run("顶端信息条模型、持久化与编排", TopBarTests.Run);
Run("顶栏多原因抑制与桌面图标可见自动隐藏规则", TopBarVisibilityTests.Run);
Run("托盘自动补齐常显和折叠图标、重试和焦点", TestTrayOverflowBootstrap);
Run("顶栏托盘左键优先显示常显和隐藏图标", TestTrayButtonRules);
Run("退出与会话收尾单步异常隔离不阻断后续任务栏恢复", TestTeardownIsolation);
Run("托盘孤儿消息角标消除法与词边界匹配规则", TestTrayAttentionOrphanMatching);
Run("Win11 原生托盘折叠区重定位几何与跨屏重夹紧规则", TrayOverflowPlacementTests.Run);
Run("托盘图标标签、动态提示、中文短名与版本信息匹配", TestTrayArtworkMatching);
Run("传统托盘图标按唯一应用名称补齐，账号、版本号和相近名称不串图", TestClassicTrayArtwork);
Run("顶栏搜索匹配、热键与 v29 迁移", TopBarSearchTests.Run);
Run("显式设置搜索与计时命令", LauncherActionTests.Run);
Run("会话暂存批量添加、去重、移除与上限", LauncherFileStashTests.Run);
Run("动态信息岛按临时反馈、计时截止与待办切换", TopBarActivityTests.Run);
Run("顶栏内联搜索的行组成与浏览器兜底", TopBarSearchRowTests.Run);
Run("补充搜索结果剔除已不存在的本机路径", SupplementalSearchRulesTests.Run);
Run("应用显示名规范化（电商客户端与控制面板）与固定去重规则", AppDisplayNameAndShortcutsTests.Run);
Run("全局快捷键、总览卡收藏文件夹与频次排序、分组盒临时固定展开", QuickAccessAndHotkeysTests.Run);
Run("备份列表与重启后恢复", TestBackupRestore);
Run("首次引导只对新安装显示", TestOnboardingFlagMigration);
Run("主题导出不含个人信息", TestThemeExportExcludesPersonalInfo);
Run("主题包往返与相对布局", TestThemePackageRoundTripAndRelativeLayout);
Run("主题包拒绝不安全内容", TestThemePackageRejectsUnsafeContent);
Run("主题值规范化", TestThemeValueNormalization);
Run("主题应用槽位匹配", TestThemeSlotBindingResolution);
Run("主题预览图往返读取", ThemePreviewTests.TestValidPreviewRoundTrips);
Run("主题包无预览图时正常读取", ThemePreviewTests.TestMissingPreviewIsFine);
Run("非 PNG 预览图被忽略", ThemePreviewTests.TestNonPngPreviewIsIgnored);
Run("超大预览图被拒绝", ThemePreviewTests.TestOversizedPreviewIsRejected);
Run("带预览图的导出仍不含个人信息", ThemePreviewTests.TestExportWithPreviewStillHasNoPersonalData);
Run("清爽桌面只改图标位", CleanDesktopTests.TestOnlyTheIconBitChanges);
Run("清爽桌面隐藏与恢复计划", CleanDesktopTests.TestHideAndRestorePlans);
Run("显示桌面判定与提升回落规则", DesktopSurfaceTests.TestShownStateAndActions);
Run("显示桌面判定中外壳窗口的归类", DesktopSurfaceTests.TestOrdinaryWindowClassification);
Run("显示桌面判定中 WorkerW 表面与工具窗过滤规则", DesktopSurfaceTests.TestSurfaceHostAndBlockerFiltering);
Run("PR-2 核心回归：休眠误报消除与纵向双屏任务栏上界约束", BugRegressionTests.Run);
Run("更新版本号与每日检查节奏", UpdateServiceTests.TestVersionAndSchedule);
Run("应用内更新启动确认及恢复", UpdateRecoveryTests.Run);
Run("更新发布信息解析与安全过滤", UpdateServiceTests.TestReleaseParsing);
Run("检查更新结果与请求内容（离线桩）", UpdateServiceTests.TestCheck);
Run("更新后清理下载的安装包与旧安装日志", UpdateServiceTests.TestLeftoverCleanup);
Run("更新安装包大小与 SHA-256 校验", UpdateServiceTests.TestVerifiedDownload);
Run("镜像分段下载、中断续传与完整包回退", UpdateServiceTests.TestRangeDownload);
Run("更新设置 v20 迁移与保存", UpdateServiceTests.TestStateMigration);
Run("更新检查 302 发现零 API 调用与 HEAD 回退", UpdateServiceTests.TestRedirectDiscoverySkipsApiWhenUpToDate);
Run("更新检查 API 403 限流走 SHA256SUMS 降级与安全校验", UpdateServiceTests.TestRateLimitedApiFallsBackToChecksumsAndReleasePage);
Run("更新检查限流提示与冷却窗口规则", UpdateServiceTests.TestRateLimitMessageAndCooldown);
Run("更新检查 407/代理/DNS/TLS/5xx/HttpIOException 精准分类", UpdateServiceTests.TestErrorClassificationForProxyTlsDnsAndHttpIOException);
Run("更新检查发现阶段回退、200 终址识别与 API 子超时降级", UpdateServiceTests.TestDiscoveryFallbackAndSubTimeoutResilience);
Run("更新检查 API 路径限流时钟校正与超大 Reset 钳制", UpdateServiceTests.TestApiPathRateLimitAndExtremeResetValues);
Run("更新检查逐跳重定向校验、代理 407 回退 API 与部分限流保留冷却", UpdateServiceTests.TestHopByHopRedirectsProxyFallbackAndPartialCooldown);
Run("更新检查 R2 镜像优先、子超时回退与下载双源回退校验", UpdateServiceTests.TestMirrorManifestAndDownloadFallback);
Run("清爽桌面识别用户接管", CleanDesktopTests.TestTakeoverDetection);
Run("清爽桌面无记录时关闭仍恢复显示", CleanDesktopTests.TestTurnOffWithoutRecordPlan);
Run("清爽桌面接手无记录的隐藏图标", CleanDesktopTests.TestAdoptionOfOrphanedHiddenIcons);
Run("清爽桌面检查点往返与拒绝", CleanDesktopTests.TestCheckpointRoundTripAndRejection);
Run("清爽桌面设置迁移", CleanDesktopTests.TestSettingMigration);
Run("双击桌面空白处时间与矩形判定（防三击连触）", CleanDesktopTests.TestDesktopDoubleClickDetection);
Run("双击桌面空白处窗口祖先链与 MSAA 空白判定", CleanDesktopTests.TestDesktopDoubleClickHitRules);
Run("双击桌面空白处设置默认值、迁移与主题导出隔离", CleanDesktopTests.TestDoubleClickSettingDefaultsMigrationAndThemeIsolation);
Run("空状态文件从备份恢复且不覆盖备份", () => CleanDesktopTests.TestStateFallsBackToBackup(primaryMissing: false));
Run("主状态文件缺失时从备份恢复", () => CleanDesktopTests.TestStateFallsBackToBackup(primaryMissing: true));
Run("整体风格迁移与取值范围", ThemeStyleTests.TestStyleMigrationAndLimits);
Run("晴雪布局", SnowLayoutTests.Run);
Run("磨砂卡片底图", WallpaperFrostTests.Run);
Run("作者同款外观", AuthorLookTests.Run);
Run("卡片外观配色与居中时钟布局", ThemeStyleTests.TestGlassAndCenterClockPreset);
Run("内置卡片是否跟随全局外观", ThemeStyleTests.TestComponentLookFollowsSharedMaterial);
Run("主题包写入并清洗官方出处", ThemeStyleTests.TestThemeSourceProvenance);
Run("内置材质在亮暗壁纸上的墨色对比度", ThemeStyleTests.TestBuiltInMaterialReadabilityContrast);
Run("天气卡片最小高度随字号与疏密缩放", ThemeStyleTests.TestWeatherCardMinimumHeightScalesWithFontAndDensity);
Run("卡片折叠与条目增删动效规格", ThemeStyleTests.TestWp6CardMotionRules);
Run("设置窗口尺寸与最小尺寸不超过显示器工作区", ThemeStyleTests.TestSettingsWindowSizingRules);
Run("设置中心更多选项折叠映射与搜索展开规则", SettingsFoldRulesTests.Run);
Run("设置中心外观集中四行状态与摘要", AppearancePartLookRulesTests.Run);
Run("设置中心分组导航、旧 Bars 迁移与页面键规范化", SettingsNavigationRulesTests.Run);
Run("强制新人引导 4 步流程、模式对齐与关闭门禁规则", OnboardingFlowRulesTests.Run);
Run("设置首页「我想…」任务入口定义与目标校验", SettingsQuickActionsTests.Run);
Run("设置中心与全应用术语通俗化映射与搜索同义词校验", UserFacingTermsTests.Run);
Run("卡片默认名称、重命名提交与组件列表溢出计数规则", WidgetTitleAndListRulesTests.Run);
Run("时钟排版预设、Schema v47 迁移与 0.2.66 降级缺字段回退", ThemeStyleTests.TestClockLayoutPresetsAndMigration);
Run("时钟水平对齐跟随、覆盖与旧配置迁移", ThemeStyleTests.TestClockHorizontalAlignment);
Run("分组盒鼠标离开 5 秒自动收起规则与 Schema v48 迁移", ThemeStyleTests.TestFileBoxAutoCollapseRulesAndSchemaV48Migration);
Run("全局统一外观摘要文本", ThemeStyleTests.TestDescribeSharedLookSummary);
Run("无底板与接近透明时钟预设的日期与数字可读性", ThemeStyleTests.TestUnbackedClockReadability);
Run("WP9 无底板推荐效果保留自定义文字色并一键切换", ThemeStyleTests.TestWp9RecommendedClearLook);
Run("WP10 折叠摘要规则仅输出数量且按视图统计未完成项", ThemeStyleTests.TestWp10CardFoldSummaries);
Run("无底板与接近透明时次要文字通用规则及阈值切换", ThemeStyleTests.TestNearClearSecondaryTextUsesPrimaryInk);
Run("切换全局材质时保留自定义文字颜色", ThemeStyleTests.TestMaterialSwitchPreservesCustomTextColor);
Run("天气矢量图标覆盖全部 WMO 描述", ThemeStyleTests.TestWeatherIconMapping);
Run("统一圆角与标题色标默认值", ThemeStyleTests.TestDefaultRadiusAndHeaderTagDefaults);
Run("Schema v46 旧默认值精确迁移", ThemeStyleTests.TestSchemaV46LegacyDefaultsMigration);
Run("Dock 不透明度对照与迁移后一致性", ThemeStyleTests.TestDockOpacityFormulaTable);
Run("四种竖屏预设边界、最小尺寸与横屏坐标", ThemeStyleTests.TestPortraitPresets);
Run("任务栏只在两角唤出时底边细条的位置", ThemeStyleTests.TestTaskbarCornerStrip);
Run("任务栏底边夹紧区域与两角留空", TaskbarEdgeGuardTests.Run);
Run("应用 GC 保守内存配置生效（RuntimeHostConfigurationOption）", MemoryConfigTests.TestGcConserveMemoryRuntimeConfig);
Run("待办切换周历与列表时保持近侧边缘对齐与原位恢复", TestTodoViewPlacementRules);
Run("主题包整体风格与自定义图标往返", ThemeStyleTests.TestStyleAndIconsRoundTrip);
Run("主题包丢弃不安全图标", ThemeStyleTests.TestUnsafeIconsAreDropped);
Run("主题包清单校验", ThemeStyleTests.TestManifestIsValidated);
Run("备份列表摘要", BackupSummaryTests.TestBackupIsDescribed);
Run("备份可以删除且目录外被拒绝", BackupSummaryTests.TestBackupCanBeDeleted);
Run("新建卡片标题不重名", BackupSummaryTests.TestNewCardTitlesAreUnique);
Run("无法读取的状态文件以默认状态启动并留存", StateRecoveryTests.TestUnreadableStateStartsFromDefaults);
Run("无效文件映射路径恢复且保留有效备份", () => StateRecoveryTests.TestInvalidFileMappingPathRecovery(hasBackup: true));
Run("没有备份时保留其他可用配置和文件映射", () => StateRecoveryTests.TestInvalidFileMappingPathRecovery(hasBackup: false));
Run("待办折叠状态迁移与持久化", StateRecoveryTests.TestTodoCollapseStateMigratesAndPersists);
Run("像素尺寸过大的 PNG 被拒绝", StateRecoveryTests.TestHugePngIsRejected);
Run("读取 Rainmeter 皮肤的字体、颜色和底板", RainmeterLookTests.TestPerformanceSkinLook);
Run("快捷入口列表规则", StateRecoveryTests.TestQuickPlaceRules);
Run("LocalStateStore 启动后首次保存按字节比对并保持所有安全保护", StateRecoveryTests.TestFirstSaveAfterLoadSkipsRedundantDiskReadAndPreservesProtections);
Run("Rainmeter 皮肤变量与空皮肤", RainmeterLookTests.TestVariablesAndEmptySkins);
Run("显示桌面受控窗口遮挡判定与回落边界", TestDesktopSurfaceRegression);
Run("清空待办与隐藏快捷入口在重启和迁移后不复活", TestEmptyTodoAndHiddenQuickLaunchDoNotResurrect);
Run("多屏独立档案、逐屏栏设置、旧配置迁移与混合缩放", MultiScreenTests.RunAll);
Run("外设电量：Windows 原生来源、并发取消、刷新间隔与陈旧快照", PeripheralBatteryTests.RunAll);
Run("诊断摘要格式化、脱敏规则、邮件链接长度上限与完整日志白名单打包", DiagnosticReportTests.RunAll);
Run("继承 RedirectionGuard 时的重新启动判定与命令行拼接", RedirectionGuardRelaunchTests.Run);
Run("单实例再次启动唤醒设置与 Dock 自启动识别", SingleInstanceActivationTests.Run);
Run("顶栏电源动作文案映射、能力判定与两步确认状态机", PowerActionTests.Run);
Run("顶栏断网图标对齐、PDH CPU 采样与输入法 CapsLock 徽标修复", TopBarFixesTests.Run);
Run("界面文字大小与圆角使用统一数值", UiScaleTests.Run);
Run("文件收纳盒单盒整理范围、未设规则仅清理与启动延迟重探", FileBoxFixesTests.Run);
Run("文件收纳盒重命名原文件：名称规则、磁盘改名、同名保护与映射跟随", OriginalFileRenameTests.Run);
Run("本机文件搜索规则（Everything/Windows 索引与提示）与托盘双开/Defender 菜单放置规则", SearchAndTrayFixesTests.Run);
Run("频谱逐屏暂停与不透明度、天气宽高自适应缩放与收纳盒紧凑标题组共享", PrCardsBatchTests.Run);
Run("旧版播放设置迁移保留菜单、顶栏顺序、其余 Dock 设置及同款撤销", Step3IntegrationTests.PlaybackMigration);
Run("旧版主题中播放模块的名称与编号兼容", ThemeStyleTests.TestLegacyPlaybackOrder);
Run("卡片格子：三档尺寸、拖动选档、样式、卡片大小、旧卡保持自由尺寸与主题", CardTileTests.Run);
Run("时间卡月历的待办圆点：到期、过期、已完成与跨卡汇总", TodoCalendarMarksTests.Run);
Run("待办日期与提醒：日期标签、快捷预设、到点/贪睡/确认、全屏专注助手抑制与 v90→v91 迁移", TodoReminderTests.Run);
Run("天气逐小时：同一次请求、从当前小时起取 6 小时、缺值与旧回复", WeatherHourlyTests.Run);
Run("计时卡片：默认关闭与安全迁移、置顶抑制矩阵、倒计时/番茄/提醒规则、使用日志与主题隐私隔离", FocusAssistantTests.Run);
Run("循环提醒：未打卡补记、提前与撤销打卡留痕、跨日与暂停结算、静默后手动开始", FocusReminderSettlementTests.Run);
Run("第三步联合集成：v77→v78 多屏安全迁移与跨模块主题隐私导出隔离", Step3IntegrationTests.Run);
Run("任务栏 StuckRects3 持久化清理、XAML 六项熔断保护与故障注入防崩溃循环", TaskbarFixTests.Run);

if (failures.Count > 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
    return 1;
}

Console.WriteLine("全部核心烟雾测试通过。");
return 0;

void Run(string name, Action test)
{
    try
    {
        test();
        Console.WriteLine($"通过：{name}");
    }
    catch (Exception ex)
    {
        failures.Add($"失败：{name} - {ex}");
    }
}

static void TestLauncherAppCategories()
{
    Assert(LauncherAppCategoryRules.Classify("办公", @"C:\Program Files\Microsoft Office\WINWORD.EXE", null)
        == LauncherAppCategory.Office, "已知程序应按文件名分类并忽略大小写");
    Assert(LauncherAppCategoryRules.Classify("Cursor", @"C:\Apps\Cursor.exe", null)
        == LauncherAppCategory.Ai
        && LauncherAppCategoryRules.Classify("Gemini", @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", "--app-id=abc")
        == LauncherAppCategory.Ai
        && LauncherAppCategoryRules.Classify("ChatGPT", "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App", null)
        == LauncherAppCategory.Ai, "AI 客户端、AI 编程工具与 PWA/商店 AI 入口应归入 AI");
    Assert(LauncherAppCategoryRules.Classify("千问办公", @"C:\Apps\QianwenOffice.exe", null) == LauncherAppCategory.Ai
        && LauncherAppCategoryRules.Classify("通义千问", @"C:\Apps\tongyi.exe", null) == LauncherAppCategory.Ai
        && LauncherAppCategoryRules.Classify("T3 Code (Nightly)", @"C:\Apps\t3code.exe", null) == LauncherAppCategory.Ai,
        "千问、T3 Code 等 AI 客户端应归入 AI");
    var sparse = LauncherAppCategoryRules.ResolveEffectiveCategories(
        [("manual", LauncherAppCategory.Games, true), ("auto", LauncherAppCategory.MediaAndEntertainment, false)],
        StringComparer.Ordinal);
    Assert(sparse["manual"] == LauncherAppCategory.Games && sparse["auto"] == LauncherAppCategory.Unclassified,
        "手动改过的类别即使不满 3 个也保留，自动的才并入其他应用");
    Assert(LauncherAppCategoryRules.Classify("设计", @"C:\Apps\Photoshop.exe", null)
        == LauncherAppCategory.Design
        && LauncherAppCategoryRules.Classify("AutoCAD 2026", @"C:\Autodesk\acad.exe", null)
        == LauncherAppCategory.Design, "Photoshop 与制图软件应进入设计创作");
    Assert(LauncherAppCategoryRules.Classify("影音", @"C:\Apps\vlc.exe", null)
        == LauncherAppCategory.MediaAndEntertainment, "VLC 应进入影音娱乐");
    Assert(LauncherAppCategoryRules.Classify("网盘", @"C:\Apps\baidunetdisk.exe", null)
        == LauncherAppCategory.SystemTools, "网盘与传输工具应归入系统与工具");
    Assert(LauncherAppCategoryRules.Classify("开发", @"C:/Tools/Code.exe", "--profile personal")
        == LauncherAppCategory.Development, "正斜杠路径与启动参数应保留用途分类");
    Assert(LauncherAppCategoryRules.Classify("游戏", @"C:\Games\Steam.exe", null)
        == LauncherAppCategory.Games
        && LauncherAppCategoryRules.Classify("小黑盒", @"C:\Apps\custom.exe", null)
        == LauncherAppCategory.Games, "已知游戏平台与游戏助手应归入游戏");
    Assert(LauncherAppCategoryRules.Classify("卸载 Chrome", @"C:\Apps\chrome.exe", null)
        == LauncherAppCategory.Auxiliary
        && LauncherAppCategoryRules.Classify("Chrome", @"C:\Apps\chrome.exe", "--uninstall")
        == LauncherAppCategory.Auxiliary, "维护入口应优先于程序本身的用途");
    Assert(LauncherAppCategoryRules.Classify("Visual Studio Installer", @"C:\Tools\vs_installer.exe", null)
        == LauncherAppCategory.Auxiliary
        && LauncherAppCategoryRules.Classify("Inno Setup Documentation", @"C:\Inno\ISetup.chm", null)
        == LauncherAppCategory.Auxiliary
        && LauncherAppCategoryRules.Classify("Git Release Notes", @"C:\Git\ReleaseNotes.html", null)
        == LauncherAppCategory.Auxiliary
        && LauncherAppCategoryRules.Classify("帮助文档", @"C:\Apps\doc.exe", null)
        == LauncherAppCategory.Auxiliary, "安装器、帮助文档与发行说明应进入辅助入口");
    Assert(LauncherAppCategoryRules.Classify("检查更新", @"C:\Tools\Updater.exe", null)
        == LauncherAppCategory.Auxiliary
        && LauncherAppCategoryRules.Classify("Discord", @"C:\Tools\Update.exe", "--processStart Discord.exe")
        == LauncherAppCategory.Unclassified, "更新启动器须区分更新入口和应用启动包装器");
    Assert(LauncherAppCategoryRules.Classify("Calculator",
        "shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", null)
        == LauncherAppCategory.SystemTools, "已知打包程序身份应可识别");
    Assert(LauncherAppCategoryRules.Classify("供应商软件", @"C:\Apps\tool.exe", null, @"Programs\JetBrains")
        == LauncherAppCategory.Development, "专用开始菜单文件夹可作为辅助线索");
    Assert(LauncherAppCategoryRules.Classify("Office 游戏地图工具", @"C:\Tools\unknown.exe", null, @"C:\Office\Tools")
        == LauncherAppCategory.Unclassified, "泛化名称与近似文件夹不能决定用途");
    Assert(LauncherAppCategoryRules.Classify("未知", "bad\0target", null)
        == LauncherAppCategory.Unclassified, "无效路径应安全保留为其他");
    Assert(LauncherAppCategoryRules.DisplayName(LauncherAppCategory.Unclassified) == "其他应用"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.Office) == "办公学习"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.Ai) == "AI 应用"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.WebAndCommunication) == "聊天上网"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.Games) == "游戏休闲"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.Design) == "设计创作"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.SystemTools) == "系统工具"
        && LauncherAppCategoryRules.DisplayName(LauncherAppCategory.Auxiliary) == "辅助入口",
        "分类标题应使用统一显示名称");

    // 少于 3 项的自动分类应自动收拢至「其他」，但人工归类与辅助入口应保留。
    var resolved = LauncherAppCategoryRules.ResolveEffectiveCategories(
        [
            ("w1", LauncherAppCategory.Office, false),
            ("w2", LauncherAppCategory.Office, false),
            ("w3", LauncherAppCategory.Office, false),
            ("g1", LauncherAppCategory.Games, false),
            ("g2", LauncherAppCategory.Games, false),
            ("d1", LauncherAppCategory.Design, true),
            ("aux", LauncherAppCategory.Auxiliary, false)
        ], StringComparer.Ordinal);
    Assert(resolved["w1"] == LauncherAppCategory.Office
        && resolved["g1"] == LauncherAppCategory.Unclassified
        && resolved["g2"] == LauncherAppCategory.Unclassified
        && resolved["d1"] == LauncherAppCategory.Design
        && resolved["aux"] == LauncherAppCategory.Auxiliary,
        "不足 3 项的自动类别应折叠为其他，人工指定类别与辅助入口应保留");

    // 文件形态分类与最近时间分段规则。
    Assert(LauncherFileCategoryRules.Classify(@"C:\Docs\报告.pdf", isFolder: false) == LauncherFileCategory.Document
        && LauncherFileCategoryRules.Classify(@"C:\Pics\截图.PNG", isFolder: false) == LauncherFileCategory.Image
        && LauncherFileCategoryRules.Classify(@"C:\Video\演示.mp4", isFolder: false) == LauncherFileCategory.Media
        && LauncherFileCategoryRules.Classify(@"C:\Archive\素材.7z", isFolder: false) == LauncherFileCategory.Archive
        && LauncherFileCategoryRules.Classify(@"C:\Work\项目", isFolder: true) == LauncherFileCategory.Folder
        && LauncherFileCategoryRules.Classify(@"C:\Unknown\file.xyz", isFolder: false) == LauncherFileCategory.Other,
        "文件形态规则应按文件夹与常见扩展名归类");
    var today = new DateTime(2026, 11, 21);
    Assert(LauncherFileCategoryRules.RecentBucket(new DateTimeOffset(2026, 11, 21, 9, 0, 0, TimeSpan.Zero), today) == "今天"
        && LauncherFileCategoryRules.RecentBucket(new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero), today) == "本周"
        && LauncherFileCategoryRules.RecentBucket(new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), today) == "更早",
        "最近使用时间分段应正确划分今天/本周/更早");

    var temp = Directory.CreateTempSubdirectory("BingLanLauncherCategories-");
    try
    {
        var store = new LocalStateStore(temp.FullName);
        File.WriteAllText(store.StatePath, """
            {
              "SchemaVersion": 53,
              "LauncherAppCategoryOverrides": {
                "legacy-storage": 3,
                "legacy-maps": 5,
                "valid-office": 1,
                "invalid": 999
              }
            }
            """);
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion
            && state.LauncherAppCategoryOverrides["legacy-storage"] == LauncherAppCategory.SystemTools
            && state.LauncherAppCategoryOverrides["legacy-maps"] == LauncherAppCategory.Unclassified
            && state.LauncherAppCategoryOverrides["valid-office"] == LauncherAppCategory.Office
            && !state.LauncherAppCategoryOverrides.ContainsKey("invalid"),
            "v53 人工分类应迁移旧类别枚举值并清理非法项");
        Assert(state.LauncherPreferences.LastTab == LauncherMainTab.Apps
            && state.LauncherPreferences.ShowRecentFiles
            && !state.LauncherPreferences.AppsSortByName
            && !state.LauncherPreferences.FilesUseListView,
            "v53 迁移后的总览卡偏好应使用合理默认值");

        const string app = "C:\\TOOLS\\WORK.EXE\0--project Office\0";
        state.LauncherAppCategoryOverrides.Clear();
        state.LauncherAppCategoryOverrides[app] = LauncherAppCategory.Design;
        state.LauncherAppCategoryOverrides["second"] = LauncherAppCategory.Unclassified;
        state.LauncherAppCategoryOverrides[""] = LauncherAppCategory.Office;
        state.LauncherAppCategoryOverrides["invalid"] = (LauncherAppCategory)999;
        state.LauncherPreferences.LastTab = LauncherMainTab.Files;
        state.LauncherPreferences.ShowRecentFiles = false;
        state.LauncherPreferences.AppsSortByName = true;
        state.LauncherPreferences.FilesUseListView = true;
        var overrides = state.LauncherAppCategoryOverrides;
        store.Save(state);
        Assert(ReferenceEquals(state.LauncherAppCategoryOverrides, overrides),
            "分类规范化应保留窗口持有的人工分类引用");
        var loaded = store.Load();
        Assert(loaded.LauncherAppCategoryOverrides.Count == 2
            && loaded.LauncherAppCategoryOverrides[app] == LauncherAppCategory.Design
            && loaded.LauncherAppCategoryOverrides["second"] == LauncherAppCategory.Unclassified,
            "人工分类与手动其他分类应保存，非法数据应清理");
        Assert(loaded.LauncherPreferences.LastTab == LauncherMainTab.Files
            && !loaded.LauncherPreferences.ShowRecentFiles
            && loaded.LauncherPreferences.AppsSortByName
            && loaded.LauncherPreferences.FilesUseListView,
            "总览卡上次停留标签、最近文件隐私开关与视图偏好应持久化");
    }
    finally
    {
        temp.Delete(recursive: true);
    }
}

static void TestLauncherLayoutBounds()
{
    var cases = new (string Name, int Left, int Top, int Width, int Height, double Dpi)[]
    {
        ("1366x768 @ 100%", 0, 32, 1366, 660, 96),
        ("1920x1080 @ 150%", 0, 48, 1920, 918, 144),
        ("1920x1080 @ 125%", 0, 40, 1920, 945, 120),
        ("1920x1080 @ 100%", 0, 32, 1920, 972, 96),
        ("2560x1600 @ 150%", 0, 48, 2560, 1440, 144),
        ("3840x2160 @ 150%", 0, 48, 3840, 1998, 144),
        ("1080x1920 竖屏 @ 100%", -1080, 32, 1080, 1812, 96),
        ("1080x1920 竖屏 @ 150%", 2560, 48, 1080, 1758, 144),
        ("极小工作区", 0, 0, 480, 360, 96)
    };

    foreach (var (name, left, top, width, height, dpi) in cases)
    {
        var bounds = LauncherLayoutRules.ComputeBounds(left, top, width, height, dpi);
        Assert(bounds.PixelLeft >= left && bounds.PixelTop >= top
            && bounds.PixelLeft + bounds.PixelWidth <= left + width
            && bounds.PixelTop + bounds.PixelHeight <= top + height,
            $"{name} 面板必须完整位于工作区内");
        var topGap = bounds.PixelTop - top;
        var bottomGap = (top + height) - (bounds.PixelTop + bounds.PixelHeight);
        Assert(Math.Abs(topGap - bottomGap) <= 1, $"{name} 面板应相对工作区垂直居中");
        var leftGap = bounds.PixelLeft - left;
        var rightGap = (left + width) - (bounds.PixelLeft + bounds.PixelWidth);
        Assert(Math.Abs(leftGap - rightGap) <= 1, $"{name} 面板应相对工作区水平居中");
        Assert(bounds.NavigationDipWidth is >= 112 and <= 164, $"{name} 侧栏宽度应在安全范围内");
    }

    var smallLaptop = LauncherLayoutRules.ComputeBounds(0, 48, 1920, 918, 144); // 1280x612 DIP
    var fourK = LauncherLayoutRules.ComputeBounds(0, 48, 3840, 1998, 144);     // 2560x1332 DIP
    var portrait = LauncherLayoutRules.ComputeBounds(0, 32, 1080, 1812, 96);   // 1080x1812 DIP
    Assert(smallLaptop.DipHeight <= 552 && smallLaptop.DipWidth < fourK.DipWidth && smallLaptop.DipHeight < fourK.DipHeight,
        "小屏应留出合理上下呼吸空间，大屏应按比例放大至舒适上限");
    Assert(portrait.DipHeight > smallLaptop.DipHeight && portrait.DipWidth <= 900,
        "竖屏应采用纵向比例而不是扁平横条");

    double Pinned(int count, IconSizeLevel size = IconSizeLevel.Standard) =>
        LauncherLayoutRules.PinnedHeight(fourK.DipWidth, fourK.DipHeight, count, size);
    Assert(Pinned(0) == Pinned(1) && Pinned(1) == Pinned(9)
        && Pinned(10) - Pinned(9) == IconSizeRules.LauncherTileHeight(IconSizeLevel.Standard)
        && Pinned(11) == Pinned(10) && Pinned(11) < fourK.DipHeight,
        "已固定页应按实际图标行数收起留白，空页保留一行提示空间");
    Assert(Pinned(9, IconSizeLevel.Large) > Pinned(9) && Pinned(10, IconSizeLevel.Small) < Pinned(10)
        && Pinned(64) == fourK.DipHeight, "图标尺寸应影响固定页高度，多行时不超出标准面板");
    Assert(LauncherLayoutRules.PinnedHeight(520, 600, 5, IconSizeLevel.Standard) > Pinned(5)
        && LauncherLayoutRules.PinnedHeight(520, 300, 11, IconSizeLevel.Standard) == 300,
        "窄屏固定页要留出换行标签并服从工作区高度");
    var portraitTablet = LauncherLayoutRules.ComputeBounds(0, 0, 768, 1280, 192);
    Assert(LauncherLayoutRules.HeaderRows(portraitTablet.DipWidth) == 3
        && LauncherLayoutRules.HeaderRows(520) == 2 && LauncherLayoutRules.HeaderRows(840) == 1
        && LauncherLayoutRules.ToolbarHeight(portraitTablet.DipWidth) == LauncherLayoutRules.ToolbarHeight(520) + 48,
        "200% 缩放的窄竖屏应给搜索框独立一行，固定页和快捷命令按实际行数留出高度");
}

static void TestTodo()
{
    var defaultWidget = TodoService.CreateDefaultWidget();
    Assert(defaultWidget.Items.Count == 0, "新建待办卡片应为空白（不自带占位行）");

    var widget = new TodoWidgetState();
    var first = TodoService.Add(widget, "第一项");
    var second = TodoService.Add(widget, "第二项");
    first.Text = "已编辑";
    first.IsCompleted = true;
    Assert(TodoService.Move(widget, second.Id, -1), "第二项应可上移");
    Assert(widget.Items[0].Id == second.Id, "排序结果错误");
    Assert(widget.Items[1].Text == "已编辑" && widget.Items[1].IsCompleted, "编辑或完成状态错误");
    Assert(TodoService.RemoveCompleted(widget) == 1, "应只清理一条已完成待办");
    Assert(widget.Items.Count == 1 && widget.Items[0].Id == second.Id && widget.Items[0].Order == 0,
        "清理已完成后应保留未完成待办并重新排序");
    Assert(TodoService.RemoveCompleted(widget) == 0, "没有已完成待办时不应删除");
}

static void TestRemoveBlank()
{
    var widget = new TodoWidgetState();
    var kept = TodoService.Add(widget, "有内容");
    TodoService.Add(widget, "");
    TodoService.Add(widget, "   ");
    var typing = TodoService.Add(widget, "", DateTime.Today.AddDays(-1));
    var done = TodoService.Add(widget, "已完成");
    done.IsCompleted = true;

    var removed = TodoService.RemoveBlank(widget, x => x.Id == typing.Id);
    Assert(removed.Count == 2 && removed.All(x => string.IsNullOrWhiteSpace(x.Text)),
        "应删除空串与纯空白两条待办");
    Assert(widget.Items.Select(x => x.Id).SequenceEqual([kept.Id, typing.Id, done.Id]),
        "有内容、已完成与正在输入的条目应保留且相对顺序不变");
    Assert(widget.Items.Select(x => x.Order).SequenceEqual([0, 1, 2]), "删除后 Order 应重新连续编号");

    removed = TodoService.RemoveBlank(widget);
    Assert(removed.Single().Id == typing.Id && widget.Items.Count == 2, "结束输入后空白条目也应删除");
    Assert(TodoService.RemoveBlank(widget).Count == 0, "没有空白条目时不应删除");
}

static void TestUiStallDetector()
{
    var detector = new UiStallDetector(2000);
    Assert(detector.CanSend, "初始应可发送探测");
    detector.Sent(1000);
    Assert(!detector.CanSend, "探测未应答前不应再发");
    Assert(detector.Check(2999) is null, "未超过阈值不算卡住");
    Assert(detector.Answered(2500) is null, "及时应答不应产生记录");
    Assert(detector.CanSend, "应答后可再次发送");

    detector.Sent(10_000);
    var started = detector.Check(12_000);
    Assert(started is { Started: true, ElapsedMilliseconds: 2000 }, "超过阈值应记录卡住开始");
    Assert(detector.IsStalled, "卡住期间状态应为卡住");
    Assert(detector.Check(20_000) is null, "同一次卡住只记录一次开始");
    var ended = detector.Answered(25_000);
    Assert(ended is { Started: false, ElapsedMilliseconds: 15_000 }, "应答后应记录恢复与总时长");
    Assert(!detector.IsStalled && detector.CanSend, "恢复后应回到正常状态");
    Assert(detector.Answered(26_000) is null, "没有待应答探测时不应产生记录");
}

static void TestTodoDates()
{
    var widget = new TodoWidgetState();
    var today = DateTime.Today;
    var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
    // 样例日期要与今天错开，否则星期二当天「今日列表新建」与「周二任务」会落在同一格。
    var tuesday = monday.AddDays(today == monday.AddDays(1) ? 2 : 1);

    var todayEntry = TodoService.Add(widget, "今日列表新建");
    Assert(todayEntry.CreatedDate is not null, "新建待办应记录创建时间");
    Assert(todayEntry.Date == today && todayEntry.CompletedDate is null,
        "今日列表新建待办应直接落到今天日期且尚未完成");
    Assert(TodoService.ItemsForDate(widget, today).Single().Id == todayEntry.Id,
        "今日列表新建待办应立即映射到周历今天格");

    var dated = TodoService.Add(widget, "周二任务", tuesday);
    Assert(dated.Date == tuesday, "周历新增待办应落到指定日期");
    Assert(TodoService.ItemsForDate(widget, tuesday).Single().Id == dated.Id, "按日期取待办结果错误");
    // 今天可能就是周一或周二，空日期须避开这两个已放置的日期。
    var emptyDay = Enumerable.Range(0, 7).Select(offset => monday.AddDays(offset))
        .First(day => day != today && day != tuesday);
    Assert(!TodoService.ItemsForDate(widget, emptyDay).Any(), "未放置的日期不应有待办");

    Assert(TodoService.SetCompleted(widget, dated.Id, true), "应能勾选待办");
    Assert(dated.IsCompleted && dated.CompletedDate is not null, "勾选后应记录完成时间");
    var stampedAt = dated.CompletedDate!.Value;
    Assert(TodoService.SetCompleted(widget, dated.Id, true) == false, "重复勾选同状态应返回 false 且不盖戳");
    Assert(dated.CompletedDate == stampedAt, "重复勾选不应改写完成时间");
    Assert(TodoService.SetCompleted(widget, dated.Id, false), "应能取消勾选");
    Assert(!dated.IsCompleted && dated.CompletedDate is null, "取消勾选应清空完成时间");
    Assert(TodoService.SetCompleted(widget, dated.Id, true), "应能重新勾选");
    Assert(dated.CompletedDate is not null, "重新勾选应重新记录完成时间");

    // Container regeneration replays Checked events; stamping must be idempotent
    // so render passes never rewrite completion times.
    var idempotent = TodoService.Add(widget, "幂等盖戳", emptyDay);
    idempotent.IsCompleted = true;
    TodoService.StampCompletion(idempotent);
    var firstStamp = idempotent.CompletedDate;
    Thread.Sleep(2);
    TodoService.StampCompletion(idempotent);
    Assert(idempotent.CompletedDate == firstStamp, "重复盖戳应保持原完成时间不变");

    // Stamping follows the flag, covering the paths that toggle IsCompleted directly.
    var stamped = TodoService.Add(widget, "顶栏勾选", emptyDay);
    stamped.IsCompleted = true;
    TodoService.StampCompletion(stamped);
    Assert(stamped.CompletedDate is not null, "直接勾选后也应记录完成时间");
    stamped.IsCompleted = false;
    TodoService.StampCompletion(stamped);
    Assert(stamped.CompletedDate is null, "直接取消后应清空完成时间");

    // Moving inside one day only swaps neighbours of that day.
    var anotherTuesday = TodoService.Add(widget, "周二第二条", tuesday);
    Assert(TodoService.MoveWithinDate(widget, anotherTuesday.Id, -1), "同日内应可上移");
    var tuesdayItems = TodoService.ItemsForDate(widget, tuesday).ToList();
    Assert(
        tuesdayItems[0].Id == anotherTuesday.Id && tuesdayItems[1].Id == dated.Id,
        "同日内上移应只交换同日条目");
    Assert(
        widget.Items.OrderBy(x => x.Order).Select(x => x.Order)
            .SequenceEqual(Enumerable.Range(0, widget.Items.Count)),
        "移动后全局顺序应重新编号");
    Assert(!TodoService.MoveWithinDate(widget, todayEntry.Id, -1),
        "首条今日待办没有前项时不应越界移动");

    Assert(TodoService.BelongsToTodayList(todayEntry, today), "今日格子待办属于今日列表");
    Assert(!TodoService.BelongsToTodayList(dated, today), "其他日期待办不属于今日列表");

    // 旧版无日期任务在首次加载时安全回填：优先创建日期，其次完成日期，两个都缺失时才回填加载当天。
    var yesterday = today.AddDays(-1);
    var createdYesterday = new TodoItemState
    {
        Text = "旧版昨日未完成",
        Order = widget.Items.Count,
        CreatedDate = new DateTimeOffset(yesterday.AddHours(9))
    };
    var completedYesterday = new TodoItemState
    {
        Text = "旧版昨日完成",
        Order = widget.Items.Count + 1,
        IsCompleted = true,
        CompletedDate = new DateTimeOffset(yesterday.AddHours(20))
    };
    var noTimestamp = new TodoItemState { Text = "旧版无时间", Order = widget.Items.Count + 2 };
    widget.Items.AddRange([createdYesterday, completedYesterday, noTimestamp]);
    Assert(TodoService.MigrateUndatedItems(widget, today) == 3, "应回填全部旧版无日期待办");
    Assert(createdYesterday.Date == yesterday && completedYesterday.Date == yesterday && noTimestamp.Date == today,
        "旧版待办应按创建时间、完成时间和加载当天依次回填日期");
    Assert(!TodoService.BelongsToTodayList(createdYesterday, today)
            && !TodoService.BelongsToTodayList(completedYesterday, today)
            && TodoService.BelongsToTodayList(noTimestamp, today),
        "回填后的历史任务不应留在今日列表，缺时间旧数据回填到当天");

    // Clearing completed entries only reaches the today scope, never dated history.
    todayEntry.IsCompleted = true;
    Assert(
        TodoService.RemoveCompleted(widget, x => TodoService.BelongsToTodayList(x, today)) == 1,
        "清理今日应删除今日范围内的已完成待办");
    Assert(widget.Items.Any(x => x.Id == dated.Id), "其他日期的已完成历史不应被清理");
    Assert(!widget.Items.Any(x => x.Id == todayEntry.Id), "今日已完成待办应被清理");
    Assert(widget.Items.Any(x => x.Id == completedYesterday.Id), "昨日已完成历史不应被今日清理删除");

    // 完成自动下滑：勾选完成时沉入今天末尾，取消完成时回到今天未完成区末尾。
    var sinkWidget = new TodoWidgetState();
    var s1 = TodoService.Add(sinkWidget, "任务1");
    var s2 = TodoService.Add(sinkWidget, "任务2（今日日期）", today);
    var s3 = TodoService.Add(sinkWidget, "任务3");
    var otherDayItem = TodoService.Add(sinkWidget, "周二保留项", tuesday);
    s1.IsCompleted = true;
    Assert(TodoService.SinkCompleted(sinkWidget, s1.Id, DateTime.Today), "勾选首条后应自动下滑");
    var todayOrdered = sinkWidget.Items
        .Where(x => TodoService.BelongsToTodayList(x, today))
        .OrderBy(x => x.Order)
        .Select(x => x.Id)
        .ToList();
    Assert(todayOrdered.SequenceEqual([s2.Id, s3.Id, s1.Id]), "首条完成后应排在今日范围最后");
    s2.IsCompleted = true;
    Assert(TodoService.SinkCompleted(sinkWidget, s2.Id, today), "勾选第二条后应继续下滑至末尾");
    todayOrdered = sinkWidget.Items
        .Where(x => TodoService.BelongsToTodayList(x, today))
        .OrderBy(x => x.Order)
        .Select(x => x.Id)
        .ToList();
    Assert(todayOrdered.SequenceEqual([s3.Id, s1.Id, s2.Id]), "新完成的条目应排在已完成区末尾");
    s2.IsCompleted = false;
    Assert(TodoService.SinkCompleted(sinkWidget, s2.Id, today), "取消勾选末尾已完成项后应回升至未完成区末尾");
    todayOrdered = sinkWidget.Items
        .Where(x => TodoService.BelongsToTodayList(x, today))
        .OrderBy(x => x.Order)
        .Select(x => x.Id)
        .ToList();
    Assert(todayOrdered.SequenceEqual([s3.Id, s2.Id, s1.Id]), "取消完成的条目应回到已完成条目之前");
    Assert(sinkWidget.Items.Any(x => x.Id == otherDayItem.Id), "其他日期条目不应丢失");

    // 跨天后昨日完成和未完成条目都只留在昨日周历；今日列表严格显示今日日期项目。
    var rolloverWidget = new TodoWidgetState();
    var outside = TodoService.Add(rolloverWidget, "昨日未完成任务", yesterday);
    var oldCompleted = TodoService.Add(rolloverWidget, "昨日已完成任务", yesterday);
    oldCompleted.IsCompleted = true;
    TodoService.StampCompletion(oldCompleted);
    var todayFirst = TodoService.Add(rolloverWidget, "今日任务一", today);
    var todaySecond = TodoService.Add(rolloverWidget, "今日任务二", today);
    Assert(!TodoService.NormalizeTodayCompletionOrder(rolloverWidget, today),
        "历史完成项不在今日范围时不应参与今日排序");
    var todayIds = rolloverWidget.Items.Where(x => TodoService.BelongsToTodayList(x, today))
        .OrderBy(x => x.Order).Select(x => x.Id).ToList();
    Assert(todayIds.SequenceEqual([todayFirst.Id, todaySecond.Id]),
        "今日列表不得包含昨日完成或未完成项");
    Assert(TodoService.ItemsForDate(rolloverWidget, yesterday).Select(x => x.Id)
            .SequenceEqual([outside.Id, oldCompleted.Id]),
        "昨日任务应保留在原周历日期，供后续重新安排");
    Assert(!TodoService.NormalizeTodayCompletionOrder(rolloverWidget, DateTime.Today),
        "今日列表顺序已正确时不应再次改写 Order");
    Assert(TodoService.MoveToDate(rolloverWidget, outside.Id, today), "昨日未完成任务应可被用户重新安排到今天");
    Assert(TodoService.BelongsToTodayList(outside, today), "重新安排到今天后任务才进入今日列表");
}

static void TestSyncDayItems()
{
    var widget = new TodoWidgetState();
    var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
    var first = TodoService.Add(widget, "原始一", monday);
    first.IsCompleted = true;
    TodoService.StampCompletion(first);
    TodoService.Add(widget, "原始二", monday);
    TodoService.Add(widget, "别的一天", monday.AddDays(1));

    // 编辑框提交：带序号前缀与空行的文本，按行同步当天的条目。
    var kept = TodoService.SyncDayItems(widget, monday, new[] { "1. 更新一", "2. 更新二", "", "3. 新增三" });
    Assert(kept == 3, "同步后当天应保留三条");
    var dayItems = TodoService.ItemsForDate(widget, monday).ToList();
    Assert(
        dayItems[0].Text == "更新一" && dayItems[0].IsCompleted && dayItems[0].CompletedDate is not null,
        "已有序目应更新文本且保留完成状态");
    Assert(dayItems[1].Text == "更新二" && !dayItems[1].IsCompleted, "未完成序目不应被误标完成");
    Assert(
        dayItems[2].Text == "新增三" && dayItems[2].Date == monday && dayItems[2].CreatedDate is not null,
        "新增行应落到当天并记录创建时间");
    Assert(
        TodoService.ItemsForDate(widget, monday.AddDays(1)).Single().Text == "别的一天",
        "其他日期的条目不应被同步波及");

    // 行数变少：多余条目按末尾删除。
    TodoService.SyncDayItems(widget, monday, new[] { "1. 只留一条" });
    var reduced = TodoService.ItemsForDate(widget, monday).ToList();
    Assert(reduced.Count == 1 && reduced[0].Text == "只留一条", "行数变少应删除末尾多余条目");

    // 数字开头的正文不应被当成序号剥掉。
    TodoService.SyncDayItems(widget, monday, new[] { "3D建模实训", "42" });
    var numbered = TodoService.ItemsForDate(widget, monday).ToList();
    Assert(numbered.Count == 2 && numbered[0].Text == "3D建模实训" && numbered[1].Text == "42",
        "数字开头的正文不应被误剥序号");

    // 文本优先对齐：在首行已完成条目后、删除首行或首行前插入新行时，原条目的 Id 与完成状态跟随文本保留。
    TodoService.SyncDayItems(widget, monday, new[] { "任务A", "任务B" });
    var beforeEdit = TodoService.ItemsForDate(widget, monday).ToList();
    TodoService.SetCompleted(widget, beforeEdit[0].Id, true);
    var taskBId = beforeEdit[1].Id;
    TodoService.SyncDayItems(widget, monday, new[] { "任务B" });
    var afterDeleteFirst = TodoService.ItemsForDate(widget, monday).Single();
    Assert(
        afterDeleteFirst.Id == taskBId && !afterDeleteFirst.IsCompleted && afterDeleteFirst.CompletedDate is null,
        "删除已完成首行后，保留的第二行不应继承首行的完成状态");

    TodoService.SetCompleted(widget, afterDeleteFirst.Id, true);
    var completedStamp = afterDeleteFirst.CompletedDate;
    TodoService.SyncDayItems(widget, monday, new[] { "前置新任务", "任务B" });
    var afterInsertTop = TodoService.ItemsForDate(widget, monday).ToList();
    Assert(
        afterInsertTop.Count == 2
            && afterInsertTop[0].Text == "前置新任务" && !afterInsertTop[0].IsCompleted
            && afterInsertTop[1].Id == taskBId && afterInsertTop[1].IsCompleted && afterInsertTop[1].CompletedDate == completedStamp,
        "在首行前插入新任务后，原已完成条目应保持自身 Id 与完成时间戳");

    // 原位修改已完成首行文字并保留第二行时，首行位于同一锚点区间，应保留原 Id、完成状态与完成时间戳。
    TodoService.SyncDayItems(widget, monday, new[] { "任务A", "任务B" });
    var pairBefore = TodoService.ItemsForDate(widget, monday).ToList();
    TodoService.SetCompleted(widget, pairBefore[0].Id, true);
    TodoService.SetCompleted(widget, pairBefore[1].Id, false);
    var completedAId = pairBefore[0].Id;
    var completedAStamp = pairBefore[0].CompletedDate;
    var uncompletedBId = pairBefore[1].Id;
    TodoService.SyncDayItems(widget, monday, new[] { "任务A（已改名）", "任务B" });
    var pairInPlaceEdit = TodoService.ItemsForDate(widget, monday).ToList();
    Assert(
        pairInPlaceEdit.Count == 2
            && pairInPlaceEdit[0].Text == "任务A（已改名）"
            && pairInPlaceEdit[0].Id == completedAId
            && pairInPlaceEdit[0].IsCompleted
            && pairInPlaceEdit[0].CompletedDate == completedAStamp
            && pairInPlaceEdit[1].Text == "任务B"
            && pairInPlaceEdit[1].Id == uncompletedBId
            && !pairInPlaceEdit[1].IsCompleted,
        "原位修改已完成条目的文字时，应保留其原 Id、完成状态与完成时间戳");

    // 删掉已完成首行（使任务B上移到首行）并在末尾追加新任务时，末尾新任务不应跨锚点复用已删首行的完成状态与 Id。
    TodoService.SyncDayItems(widget, monday, new[] { "任务B", "末尾新增任务C" });
    var pairAfterDeleteAndAppend = TodoService.ItemsForDate(widget, monday).ToList();
    Assert(
        pairAfterDeleteAndAppend.Count == 2
            && pairAfterDeleteAndAppend[0].Text == "任务B"
            && pairAfterDeleteAndAppend[0].Id == uncompletedBId
            && !pairAfterDeleteAndAppend[0].IsCompleted
            && pairAfterDeleteAndAppend[1].Text == "末尾新增任务C"
            && pairAfterDeleteAndAppend[1].Id != completedAId
            && !pairAfterDeleteAndAppend[1].IsCompleted
            && pairAfterDeleteAndAppend[1].CompletedDate is null,
        "删掉已完成首行并在保留行之后追加新任务时，新任务不应跨锚点复用已删完成项的完成状态");

    // 删掉一条已完成的任务并同时改写相邻的另一条：无法判断改写的是哪条，新文字不得继承已删条目的完成状态。
    var deleteAndEdit = new TodoWidgetState();
    var day = DateTime.Today;
    var removedDone = TodoService.Add(deleteAndEdit, "A", day);
    TodoService.SetCompleted(deleteAndEdit, removedDone.Id, true);
    TodoService.Add(deleteAndEdit, "B", day);
    var anchorC = TodoService.Add(deleteAndEdit, "C", day);
    TodoService.SyncDayItems(deleteAndEdit, day, new[] { "D", "C" });
    var afterDeleteAndEdit = TodoService.ItemsForDate(deleteAndEdit, day).ToList();
    Assert(
        afterDeleteAndEdit.Count == 2
            && afterDeleteAndEdit[0].Text == "D" && !afterDeleteAndEdit[0].IsCompleted
            && afterDeleteAndEdit[0].CompletedDate is null && afterDeleteAndEdit[0].Id != removedDone.Id
            && afterDeleteAndEdit[1].Id == anchorC.Id,
        "删掉已完成条目的同时改写另一条，改写的行不应继承已删条目的完成状态与 Id");

    // 改写一条已完成任务的同时新增一行：行数不少于条目数，没有删除的迹象，改写的行仍保留原 Id 与完成状态。
    var editAndAdd = new TodoWidgetState();
    var doneOriginal = TodoService.Add(editAndAdd, "原文", day);
    TodoService.SetCompleted(editAndAdd, doneOriginal.Id, true);
    TodoService.SyncDayItems(editAndAdd, day, new[] { "改后", "另加一条" });
    var afterEditAndAdd = TodoService.ItemsForDate(editAndAdd, day).ToList();
    Assert(
        afterEditAndAdd.Count == 2 && afterEditAndAdd[0].Id == doneOriginal.Id
            && afterEditAndAdd[0].IsCompleted && afterEditAndAdd[1].Id != doneOriginal.Id
            && !afterEditAndAdd[1].IsCompleted,
        "改写已完成任务并同时新增一行时，被改写的行应保留 Id 与完成状态");

    // 只改一条已完成任务的文字、没有删除：行数等于条目数，照旧原地保留。
    var onlyEdit = new TodoWidgetState();
    var doneOnly = TodoService.Add(onlyEdit, "旧文字", day);
    TodoService.SetCompleted(onlyEdit, doneOnly.Id, true);
    TodoService.SyncDayItems(onlyEdit, day, new[] { "新文字" });
    var afterOnlyEdit = TodoService.ItemsForDate(onlyEdit, day).Single();
    Assert(
        afterOnlyEdit.Id == doneOnly.Id && afterOnlyEdit.IsCompleted && afterOnlyEdit.Text == "新文字",
        "只改文字时应原地保留 Id 与完成状态");
}

static void TestTodoEvents()
{
    var today = DateTime.Today;

    var widget = new TodoWidgetState();
    var todoA = TodoService.Add(widget, "待办甲");
    var todoB = TodoService.Add(widget, "待办乙");
    var timedEvent = TodoService.Add(widget, "看牙", today);
    var untimedEvent = TodoService.Add(widget, "散步", today);
    Assert(TodoService.SetKind(widget, timedEvent.Id, TodoItemKind.Event), "应能设为行程");
    Assert(TodoService.SetKind(widget, untimedEvent.Id, TodoItemKind.Event), "应能设为行程");
    Assert(TodoService.SetTime(widget, timedEvent.Id, new TimeOnly(14, 0)), "应能设置行程时间");
    Assert(TodoService.ItemsForDate(widget, today).Select(x => x.Id)
            .SequenceEqual([timedEvent.Id, untimedEvent.Id, todoA.Id, todoB.Id]),
        "同日应按行程在前排序，无时间行程排在有时间行程后");

    Assert(TodoService.SetTime(widget, untimedEvent.Id, new TimeOnly(9, 0)), "应能补设行程时间");
    Assert(TodoService.ItemsForDate(widget, today).Select(x => x.Id)
            .SequenceEqual([untimedEvent.Id, timedEvent.Id, todoA.Id, todoB.Id]),
        "补设时间后行程应按时间升序重排");

    Assert(TopBarModuleRules.CountIncompleteTodos([widget]) == 2, "行程不应计入全部未完成待办数");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget]) == 2, "行程不应计入今日未完成待办数");
    Assert(!TodoService.SetCompleted(widget, timedEvent.Id, true), "行程不应能勾选完成");
    Assert(!timedEvent.IsCompleted && timedEvent.CompletedDate is null, "行程勾选后不应产生完成状态");

    var converted = TodoService.Add(widget, "转为行程");
    Assert(TodoService.SetCompleted(widget, converted.Id, true), "转换前应能勾选待办");
    Assert(TodoService.SetKind(widget, converted.Id, TodoItemKind.Event), "应能转为行程");
    Assert(converted.Kind == TodoItemKind.Event && !converted.IsCompleted
        && converted.CompletedDate is null, "转为行程后应清掉完成状态");
    Assert(TodoService.SetKind(widget, converted.Id, TodoItemKind.Todo), "应能转回待办");
    Assert(converted.Kind == TodoItemKind.Todo, "转回待办后类型应为待办");

    var monday = new DateTime(2026, 10, 19);
    var syncWidget = new TodoWidgetState();
    var keptEvent = TodoService.Add(syncWidget, "周一例会", monday);
    TodoService.SetKind(syncWidget, keptEvent.Id, TodoItemKind.Event);
    TodoService.SetTime(syncWidget, keptEvent.Id, new TimeOnly(10, 30));
    TodoService.SyncDayItems(syncWidget, monday, new[] { "周一例会", "周一新待办" });
    var dayItems = TodoService.ItemsForDate(syncWidget, monday).ToList();
    Assert(dayItems.Count == 2 && dayItems[0].Id == keptEvent.Id
        && dayItems[0].Kind == TodoItemKind.Event
        && dayItems[0].Time == new TimeOnly(10, 30), "整日替换应保留保留行的行程类型与时间");
    Assert(dayItems[1].Kind == TodoItemKind.Todo && dayItems[1].Time is null,
        "整日替换的新行应为无时间待办");

    // 行程移到另一天后，仍排在那一天的待办之前。
    var moveWidget = new TodoWidgetState();
    var tuesday = monday.AddDays(1);
    var tuesdayTodo = TodoService.Add(moveWidget, "周二待办", tuesday);
    var movingEvent = TodoService.Add(moveWidget, "移动的行程", monday);
    TodoService.SetKind(moveWidget, movingEvent.Id, TodoItemKind.Event);
    Assert(TodoService.MoveToDate(moveWidget, movingEvent.Id, tuesday), "行程应能移到另一天");
    Assert(TodoService.ItemsForDate(moveWidget, tuesday).Select(x => x.Id)
            .SequenceEqual([movingEvent.Id, tuesdayTodo.Id]),
        "行程移到另一天后应排在该日待办之前");

    // 手动上移、拖动和整日编辑都不能把待办留在行程上面，其他日期的位置不变。
    var manualWidget = new TodoWidgetState();
    var manualEventA = TodoService.Add(manualWidget, "行程甲", monday);
    var otherDay = TodoService.Add(manualWidget, "周二条目", tuesday);
    var manualEventB = TodoService.Add(manualWidget, "行程乙", monday);
    var manualTodo = TodoService.Add(manualWidget, "手动待办", monday);
    TodoService.SetKind(manualWidget, manualEventA.Id, TodoItemKind.Event);
    TodoService.SetKind(manualWidget, manualEventB.Id, TodoItemKind.Event);
    var otherDayOrder = manualWidget.Items.IndexOf(otherDay);
    TodoService.MoveWithinDate(manualWidget, manualTodo.Id, -1);
    Assert(TodoService.ItemsForDate(manualWidget, monday).Select(x => x.Id)
            .SequenceEqual([manualEventA.Id, manualEventB.Id, manualTodo.Id]),
        "上移待办不应越过行程");
    Assert(manualWidget.Items.IndexOf(otherDay) == otherDayOrder, "上移后其他日期的位置不应变化");
    Assert(TodoService.MoveWithinDate(manualWidget, manualEventB.Id, -1)
            && TodoService.ItemsForDate(manualWidget, monday).Select(x => x.Id)
                .SequenceEqual([manualEventB.Id, manualEventA.Id, manualTodo.Id]),
        "无时间的行程之间应能手动调序");
    (manualTodo.Order, manualEventB.Order) = (manualEventB.Order, manualTodo.Order);
    Assert(TodoService.PlaceEventsFirst(manualWidget, monday)
            && TodoService.ItemsForDate(manualWidget, monday)[2].Id == manualTodo.Id,
        "拖动后应立即把行程排回待办前面");
    Assert(manualWidget.Items.IndexOf(otherDay) == otherDayOrder, "拖动重排后其他日期的位置不应变化");
    Assert(!TodoService.PlaceEventsFirst(manualWidget, monday), "已是行程在前时不应报告变化");
    TodoService.SyncDayItems(manualWidget, monday, new[] { "手动待办", "行程乙", "行程甲" });
    Assert(TodoService.ItemsForDate(manualWidget, monday).Select(x => x.Id)
            .SequenceEqual([manualEventB.Id, manualEventA.Id, manualTodo.Id]),
        "整日编辑保存后行程应排在待办前面，行程之间保留编辑顺序");

    // 未知类型（例如更新版本写入的值）不得在重排时丢失条目。
    var unknownWidget = new TodoWidgetState();
    var unknown = TodoService.Add(unknownWidget, "未知类型", monday);
    unknown.Kind = (TodoItemKind)7;
    var knownEvent = TodoService.Add(unknownWidget, "已知行程", monday);
    TodoService.SetKind(unknownWidget, knownEvent.Id, TodoItemKind.Event);
    Assert(TodoService.ItemsForDate(unknownWidget, monday).Count == 2,
        "重排时不应丢掉未知类型的条目");
}

static void TestMoveToDate()
{
    var widget = new TodoWidgetState();
    var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
    var a = TodoService.Add(widget, "没做完的", monday);
    a.IsCompleted = false;
    TodoService.Add(widget, "别的一天", monday.AddDays(1));

    Assert(TodoService.MoveToDate(widget, a.Id, monday.AddDays(3)), "应能移动到大后天");
    Assert(a.Date == monday.AddDays(3) && a.Text == "没做完的" && !a.IsCompleted,
        "跨日移动应只改日期，文字与完成状态不变");
    Assert(!TodoService.ItemsForDate(widget, monday).Any(), "源日期不应残留条目");
    Assert(TodoService.ItemsForDate(widget, monday.AddDays(3)).Single().Id == a.Id, "目标日期应有该条目");

    var b = TodoService.Add(widget, "已完成项", monday);
    b.IsCompleted = true;
    TodoService.StampCompletion(b);
    Assert(TodoService.MoveToDate(widget, b.Id, monday.AddDays(3)), "应能移动已完成项");
    var moved = TodoService.ItemsForDate(widget, monday.AddDays(3)).Single(x => x.Text == "已完成项");
    Assert(moved.IsCompleted && moved.CompletedDate is not null, "跨日移动应保留完成状态与时间");

    Assert(!TodoService.MoveToDate(widget, b.Id, monday.AddDays(3)), "移到同一日期应返回 false 且无操作");
    Assert(!TodoService.MoveToDate(widget, Guid.NewGuid(), monday), "移动不存在的条目应返回 false");

    // withinDayIndex 参数应将条目精确插回目标日期的 0-based 日内位置，并保证多日穿插下全局 Order 唯一且连续。
    var m1 = TodoService.Add(widget, "周一首项", monday);
    var m2 = TodoService.Add(widget, "周一次项", monday);
    Assert(TodoService.MoveToDate(widget, b.Id, monday, withinDayIndex: 1), "应能带 withinDayIndex 移回周一中间位置");
    var mondayOrdered = TodoService.ItemsForDate(widget, monday).Select(x => x.Id).ToList();
    Assert(
        mondayOrdered.SequenceEqual(new[] { m1.Id, b.Id, m2.Id }),
        "带 withinDayIndex 的跨日移动应精确插入指定日内下标");
    Assert(
        widget.Items.Select(x => x.Order).OrderBy(x => x).SequenceEqual(Enumerable.Range(0, widget.Items.Count)),
        "带 withinDayIndex 的跨日移动后全局 Order 应唯一且连续");
}

static void TestTodoDatePersistence()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-dates-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        var state = store.Load();
        var widget = state.TodoWidgets[0];
        widget.WeeklyView = true;
        var dated = TodoService.Add(widget, "带日期", new DateTime(2026, 10, 20));
        TodoService.SetCompleted(widget, dated.Id, true);
        store.Save(state);

        var restored = store.Load().TodoWidgets.Single();
        Assert(restored.WeeklyView, "周历视图开关未持久化");
        var restoredItem = restored.Items.Single(x => x.Text == "带日期");
        Assert(restoredItem.Date == new DateTime(2026, 10, 20), "待办日期未持久化");
        Assert(
            restoredItem.Date!.Value.Kind == DateTimeKind.Unspecified
                && restoredItem.Date.Value.TimeOfDay == TimeSpan.Zero,
            "待办日期应为无时区种类的午夜值");
        Assert(
            restoredItem.CreatedDate is not null && restoredItem.CompletedDate is not null,
            "创建与完成时间未持久化");
        Assert(store.Load().SchemaVersion > 33, "带日期的状态必须使用高于 v33 的版本，阻止旧版静默覆盖日期");

        Assert(restored.WeeklyWeekCount == 4, "周数默认值应为 4");
        Assert(!restored.WeekStartsOnSunday, "每周起始日默认应为周一");
        widget.WeeklyWeekCount = 2;
        widget.WeekStartsOnSunday = true;
        store.Save(state);
        var savedWeekly = store.Load().TodoWidgets.Single();
        Assert(savedWeekly.WeeklyWeekCount == 2 && savedWeekly.WeekStartsOnSunday, "周数与每周起始日未持久化");
        var tampered = File.ReadAllText(store.StatePath).Replace("\"WeeklyWeekCount\": 2", "\"WeeklyWeekCount\": 99");
        File.WriteAllText(store.StatePath, tampered);
        Assert(store.Load().TodoWidgets.Single().WeeklyWeekCount == 4, "越界周数应被归一化回 4");
        widget.WeeklyWeekCount = 2;
        widget.WeekStartsOnSunday = false;
        store.Save(state);

        // 周一开头 / 周日开头纯规则验证（2026-11-24 为周二，2026-11-22 为周日，2026-11-01 为周日）。
        var tuesday = new DateTime(2026, 11, 24);
        Assert(WeeklyCalendarRules.WeekStartOf(tuesday, weekStartsOnSunday: false) == new DateTime(2026, 11, 23),
            "周一开头时周二应回退到周一");
        Assert(WeeklyCalendarRules.WeekStartOf(tuesday, weekStartsOnSunday: true) == new DateTime(2026, 11, 22),
            "周日开头时周二应回退到周日");
        Assert(WeeklyCalendarRules.WeekStartOf(new DateTime(2026, 11, 22), weekStartsOnSunday: false) == new DateTime(2026, 11, 16),
            "周一开头时周日应归属前一周周一");
        Assert(WeeklyCalendarRules.WeekStartOf(new DateTime(2026, 11, 22), weekStartsOnSunday: true) == new DateTime(2026, 11, 22),
            "周日开头时周日即为本周起始");
        Assert(WeeklyCalendarRules.WeekdayHeaders(false).SequenceEqual(["周一", "周二", "周三", "周四", "周五", "周六", "周日"])
            && WeeklyCalendarRules.WeekdayHeaders(true).SequenceEqual(["周日", "周一", "周二", "周三", "周四", "周五", "周六"]),
            "周历表头应随每周起始日切换");
        Assert(WeeklyCalendarRules.IsWeekendColumn(5, false) && WeeklyCalendarRules.IsWeekendColumn(6, false)
            && !WeeklyCalendarRules.IsWeekendColumn(0, false)
            && WeeklyCalendarRules.IsWeekendColumn(0, true) && WeeklyCalendarRules.IsWeekendColumn(6, true)
            && !WeeklyCalendarRules.IsWeekendColumn(5, true),
            "周末列索引应随每周起始日同步移动");
        Assert(WeeklyCalendarRules.LeadingDaysForMonth(new DateTime(2026, 11, 1), weekStartsOnSunday: false) == 6
            && WeeklyCalendarRules.LeadingDaysForMonth(new DateTime(2026, 11, 1), weekStartsOnSunday: true) == 0,
            "月首偏移应区分周一与周日开头");

        // A file written by the official build carries no date fields; loading migrates
        // it into today's calendar scope so it cannot remain permanently in future today lists.
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 33,
              "TodoWidgets": [
                {
                  "Title": "官方版数据",
                  "HideCompleted": false,
                  "Items": [
                    { "Id": "11111111-2222-3333-4444-555555555555", "Text": "官方待办", "IsCompleted": true, "Order": 0 }
                  ]
                }
              ]
            }
            """);
        var fromOfficial = store.Load().TodoWidgets.Single();
        Assert(fromOfficial.Items.Single().Date == DateTime.Today,
            "官方旧数据缺少日期时应回填到首次加载当天");
        Assert(fromOfficial.WeeklyWeekCount == 4, "官方旧格式文件（缺周数字段）应取默认值 4");
        store.Save(store.Load());
        using var saved = JsonDocument.Parse(File.ReadAllText(store.StatePath));
        Assert(
            saved.RootElement.GetProperty("SchemaVersion").GetInt32() == AppState.CurrentSchemaVersion,
            "旧状态保存后应使用当前版本");
        Assert(
            saved.RootElement.GetProperty("TodoWidgets")[0].GetProperty("Items")[0]
                .GetProperty("Date").GetDateTime().Date == DateTime.Today,
            "迁移后的旧版待办保存后应保留回填日期，重启后不漂移");
        using var backup = JsonDocument.Parse(File.ReadAllText(store.StatePath + ".bak"));
        Assert(backup.RootElement.GetProperty("SchemaVersion").GetInt32() > 33
            && backup.RootElement.GetProperty("TodoWidgets")[0].GetProperty("Items")[0]
                .GetProperty("Text").GetString() == "官方待办",
            "上一份有效状态应保留内容并升级备份格式，阻止旧版回退读取 v33 备份");

        // Existing weekly-view v33 files must also preserve their calendar data.
        store.Save(state);
        var weeklyV33 = File.ReadAllText(store.StatePath).Replace(
            $"\"SchemaVersion\": {AppState.CurrentSchemaVersion}", "\"SchemaVersion\": 33");
        File.WriteAllText(store.StatePath, weeklyV33);
        var migrated = store.Load();
        var migratedItem = migrated.TodoWidgets.Single().Items.Single(x => x.Id == dated.Id);
        Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion
            && migrated.TodoWidgets.Single().WeeklyView
            && migrated.TodoWidgets.Single().WeeklyWeekCount == 2
            && migratedItem.Date == dated.Date
            && migratedItem.CreatedDate == dated.CreatedDate
            && migratedItem.CompletedDate == dated.CompletedDate,
            "迁移周历 v33 文件应保留日期、时间戳和视图设置");
        File.WriteAllText(store.StatePath + ".bak", weeklyV33);
        File.WriteAllText(store.StatePath, "");
        store.Save(store.Load());
        using var recoveredBackup = JsonDocument.Parse(File.ReadAllText(store.StatePath + ".bak"));
        Assert(recoveredBackup.RootElement.GetProperty("SchemaVersion").GetInt32() == AppState.CurrentSchemaVersion
            && store.Load().TodoWidgets.Single().Items.Single(x => x.Id == dated.Id).Date == dated.Date,
            "从 v33 备份恢复后，主文件和有效备份均应升级且保留日期");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestTodoEventPersistence()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-events-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);

        // v38 文件不含 Kind/Time 字段：加载后为无时间待办，既有字段保持不变。
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 38,
              "TodoWidgets": [
                {
                  "Title": "旧版待办",
                  "Items": [
                    {
                      "Id": "11111111-2222-3333-4444-555555555555",
                      "Text": "旧版待办项",
                      "IsCompleted": true,
                      "Order": 0,
                      "Date": "2026-10-20T00:00:00",
                      "CreatedDate": "2026-10-19T08:00:00+08:00"
                    }
                  ]
                }
              ]
            }
            """);
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion, "v38 状态加载后应推进到当前版本");
        var migrated = state.TodoWidgets.Single().Items.Single();
        Assert(migrated.Kind == TodoItemKind.Todo && migrated.Time is null,
            "缺少 Kind/Time 字段应默认为无时间待办");
        Assert(
            migrated.Text == "旧版待办项" && migrated.IsCompleted
                && migrated.Date == new DateTime(2026, 10, 20)
                && migrated.CreatedDate == new DateTimeOffset(2026, 10, 19, 8, 0, 0, TimeSpan.FromHours(8)),
            "v38 迁移不应改动既有字段");

        var widget = state.TodoWidgets.Single();
        var item = TodoService.Add(widget, "带时间行程");
        Assert(TodoService.SetKind(widget, item.Id, TodoItemKind.Event), "应能设为行程");
        Assert(TodoService.SetTime(widget, item.Id, new TimeOnly(14, 5)), "应能设置行程时间");
        store.Save(state);

        var reloaded = store.Load().TodoWidgets.Single().Items.Single(x => x.Text == "带时间行程");
        Assert(reloaded.Kind == TodoItemKind.Event && reloaded.Time == new TimeOnly(14, 5),
            "Kind 与 Time 保存后再加载应保持一致");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestTodoCountdown()
{
    var today = DateTime.Today;
    var widget = new TodoWidgetState();
    var todoA = TodoService.Add(widget, "待办甲");
    var countdown = TodoService.Add(widget, "交签证材料");
    var timedEvent = TodoService.Add(widget, "看牙", today);
    TodoService.SetKind(widget, timedEvent.Id, TodoItemKind.Event);
    TodoService.SetTime(widget, timedEvent.Id, new TimeOnly(9, 0));

    // 先勾选再转换：转倒数日应清掉完成状态，且之后不可勾选。
    Assert(TodoService.SetCompleted(widget, countdown.Id, true), "转换前应能勾选待办");
    Assert(TodoService.SetKind(widget, countdown.Id, TodoItemKind.Countdown), "应能设为倒数日");
    Assert(!countdown.IsCompleted && countdown.CompletedDate is null, "转为倒数日后应清掉完成状态");
    Assert(!TodoService.SetCompleted(widget, countdown.Id, true), "倒数日不应能勾选完成");

    Assert(TodoService.SetDeadline(widget, countdown.Id, today.AddDays(10)), "应能设置目标日期");
    Assert(countdown.Date == today.AddDays(10), "目标日期应写入条目日期");
    Assert(TodoService.CountdownLabel(countdown, today) == "还剩 10 天", "未来目标日应显示剩余天数");
    Assert(!TodoService.SetDeadline(widget, countdown.Id, today.AddDays(10)), "目标日未变时不应报告变化");
    Assert(TodoService.CountdownLabel(countdown, today.AddDays(10)) == "今天", "目标日当天应显示今天");
    Assert(TodoService.CountdownLabel(countdown, today.AddDays(12)) == "已过 2 天", "过期目标日应显示已过天数");
    Assert(TodoService.CountdownLabel(todoA, today) is null, "待办不应有倒数日标签");

    // 今日列表归属：倒数日无论目标日在哪一天都留在今日列表。
    Assert(TodoService.BelongsToTodayList(countdown, today), "未来目标日的倒数日应在今日列表");
    Assert(TodoService.BelongsToTodayList(countdown, today.AddDays(-30)), "过去目标日的倒数日也应在今日列表");

    // 顶栏计数排除倒数日。
    Assert(TopBarModuleRules.CountIncompleteTodos([widget]) == 1, "倒数日不应计入全部未完成待办数");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget]) == 1, "倒数日不应计入今日未完成待办数");

    // 今日列表排序：行程 → 倒数日 → 待办。
    TodoService.NormalizeTodayCompletionOrder(widget, today);
    Assert(widget.Items.OrderBy(x => x.Order).Where(x => TodoService.BelongsToTodayList(x, today))
            .Select(x => x.Id)
            .SequenceEqual([timedEvent.Id, countdown.Id, todoA.Id]),
        "今日列表应按行程、倒数日、待办排序");

    Assert(!TodoService.SetDeadline(widget, countdown.Id, null), "独立倒数日必须保留目标日期");
    Assert(countdown.DeadlineDate == today.AddDays(10), "拒绝清空时应保留目标日期");

    Assert(TodoService.SetKind(widget, countdown.Id, TodoItemKind.Todo), "应能转回待办");
    Assert(countdown.Kind == TodoItemKind.Todo, "转回后类型应为待办");

    // 模型计算属性应与规则一致，并随目标日变化刷新。
    countdown.Kind = TodoItemKind.Countdown;
    countdown.DeadlineDate = today.AddDays(3);
    Assert(countdown.CountdownLabel == "还剩 3 天", "CountdownLabel 属性应与规则一致");
    countdown.DeadlineDate = today;
    Assert(countdown.CountdownLabel == "今天", "目标日变化后属性应同步刷新");
}

static void TestTodoDueSoonAndLinks()
{
    var now = DateTime.Now;

    bool DueSoon(DateTime? deadline, TimeOnly? time = null, bool completed = false, TodoItemKind kind = TodoItemKind.Todo) =>
        TodoService.IsDueSoon(
            new TodoItemState { Kind = kind, IsCompleted = completed, DeadlineDate = deadline, DeadlineTime = time },
            now);

    Assert(DueSoon(now.Date, new TimeOnly(23, 59)), "当天带时间的截止应算临期");
    Assert(!DueSoon(now.Date.AddDays(3), new TimeOnly(0, 1)), "三天后的截止不应算临期");
    Assert(DueSoon(now.Date.AddDays(1)), "仅日期的截止在截止前一天应算临期");
    Assert(!DueSoon(now.Date.AddDays(2)), "仅日期的截止两天后不应算临期");
    Assert(DueSoon(now.Date.AddDays(-1)), "已过期的截止仍应算临期");
    Assert(!DueSoon(now.Date, new TimeOnly(23, 59), completed: true), "已完成条目不算临期");
    Assert(!DueSoon(now.Date, new TimeOnly(23, 59), kind: TodoItemKind.Event), "行程不算临期");
    Assert(!DueSoon(now.Date, new TimeOnly(23, 59), kind: TodoItemKind.Countdown), "倒数日不算临期");
    Assert(!DueSoon(null), "无截止不算临期");

    // 今日列表排列：行程 → 临期待办（近的在前）→ 倒数日 → 其余待办，完成的沉底。
    var widget = TodoService.CreateDefaultWidget();
    var plain = TodoService.Add(widget, "普通");
    var publish = TodoService.Add(widget, "发布");
    TodoService.SetKind(widget, publish.Id, TodoItemKind.Countdown);
    var weekly = TodoService.Add(widget, "周报");
    weekly.DeadlineDate = now.Date;
    weekly.DeadlineTime = new TimeOnly(23, 59);
    var firefight = TodoService.Add(widget, "救火");
    firefight.DeadlineDate = now.Date;
    firefight.DeadlineTime = new TimeOnly(12, 0);
    var meeting = TodoService.Add(widget, "评审会");
    TodoService.SetKind(widget, meeting.Id, TodoItemKind.Event);
    TodoService.SetTime(widget, meeting.Id, new TimeOnly(14, 0));
    var finished = TodoService.Add(widget, "已完");
    TodoService.SetCompleted(widget, finished.Id, true);

    TodoService.NormalizeTodayCompletionOrder(widget, DateTime.Today);
    Assert(widget.Items.Select(x => x.Text).ToList()
        .SequenceEqual(["评审会", "救火", "周报", "发布", "普通", "已完"]),
        $"今日列表应把临期待办排在倒数日前：{string.Join(",", widget.Items.Select(x => x.Text))}");

    var entry = new TodoItemState();
    Assert(TodoService.AddLinkedPaths(entry,
        [@"C:\Work\报告.docx", @"c:\work\报告.docx", "", "  ", "C:|bad"]) == 1,
        "关联应去重并丢弃空值与畸形路径");
    Assert(entry.LinkedPaths.Single() == @"C:\Work\报告.docx", "关联路径应保留原大小写");
    var folder = new TodoItemState();
    Assert(TodoService.AddLinkedPaths(folder, [@"C:\Work\资料", @"C:\Work\报告.docx"]) == 2,
        "文件与文件夹都应可关联");
    Assert(TodoService.RemoveLinkedPath(folder, @"c:\work\资料"), "移除关联应不区分大小写");
    Assert(folder.LinkedPaths.Single().EndsWith("报告.docx"), "移除后应保留其余关联");
    var capped = new TodoItemState();
    Assert(TodoService.AddLinkedPaths(capped, Enumerable.Range(0, 20).Select(i => $@"C:\Work\f{i}.txt"))
        == TodoService.MaximumLinkedPaths, "一次拖入超过上限时只加上限以内的关联");
    Assert(capped.LinkedPaths.Count == TodoService.MaximumLinkedPaths, "关联数量应封顶");

    var messy = new TodoItemState();
    messy.LinkedPaths.Add(@"C:\Work\A.txt");
    messy.LinkedPaths.Add(@"c:\work\a.txt");
    var messyWidget = new TodoWidgetState();
    messyWidget.Items.Add(messy);
    TodoService.Normalize(messyWidget);
    Assert(messy.LinkedPaths.Count == 1, "Normalize 应合并大小写重复的关联");

    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-links-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        Directory.CreateDirectory(temp);
        File.WriteAllText(store.StatePath,
            """{ "SchemaVersion": 43, "TodoWidgets": [ { "Title": "t", "Items": [ { "Text": "旧条目" } ] } ] }""");
        var v43 = store.Load();
        Assert(v43.SchemaVersion == AppState.CurrentSchemaVersion
            && v43.TodoWidgets.Single().Items.Single().LinkedPaths is { Count: 0 },
            "v43 状态迁移后关联列表应为空集合");

        v43.TodoWidgets.Single().Items.Single().LinkedPaths.Add(@"C:\Work\报告.docx");
        store.Save(v43);
        Assert(store.Load().TodoWidgets.Single().Items.Single().LinkedPaths.SequenceEqual([@"C:\Work\报告.docx"]),
            "关联路径应保存并在重载后保持");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestTodoCountdownPersistence()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-countdown-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);

        // v39 文件不含倒数日类型：加载后既有条目保持待办不变。
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 39,
              "TodoWidgets": [
                {
                  "Title": "旧版待办",
                  "Items": [
                    {
                      "Id": "11111111-2222-3333-4444-555555555555",
                      "Text": "旧版待办项",
                      "IsCompleted": true,
                      "Order": 0,
                      "Date": "2026-10-20T00:00:00",
                      "CreatedDate": "2026-10-19T08:00:00+08:00"
                    }
                  ]
                }
              ]
            }
            """);
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion, "v39 状态加载后应推进到当前版本");
        var migrated = state.TodoWidgets.Single().Items.Single();
        Assert(migrated.Kind == TodoItemKind.Todo, "缺少倒数日类型的条目应保持待办");
        Assert(
            migrated.IsCompleted && migrated.Date == new DateTime(2026, 10, 20)
                && migrated.CreatedDate == new DateTimeOffset(2026, 10, 19, 8, 0, 0, TimeSpan.FromHours(8)),
            "v39 迁移不应改动既有字段");

        var widget = state.TodoWidgets.Single();
        var item = TodoService.Add(widget, "交房租");
        Assert(TodoService.SetKind(widget, item.Id, TodoItemKind.Countdown), "应能设为倒数日");
        // SetKind starts from today, so the target must never equal the day the test runs.
        var target = DateTime.Today.AddDays(30);
        Assert(TodoService.SetDeadline(widget, item.Id, target), "应能设置目标日期");
        store.Save(state);

        var reloaded = store.Load().TodoWidgets.Single().Items.Single(x => x.Text == "交房租");
        Assert(reloaded.Kind == TodoItemKind.Countdown && reloaded.Date == target,
            "倒数日类型与目标日期保存后再加载应保持一致");
        Assert(TodoService.CountdownLabel(reloaded, target.AddDays(-30)) == "还剩 30 天",
            "重载后应能按目标日期计算剩余天数");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestTodoDeadlines()
{
    var now = new DateTime(2026, 11, 5, 10, 20, 0);
    var widget = new TodoWidgetState();
    var item = TodoService.Add(widget, "提交报告", now.Date.AddDays(-1));
    var placedOn = item.Date;
    Assert(TodoService.SetDeadline(widget, item.Id, now.Date.AddDays(2), new TimeOnly(13, 35)), "待办应能设置截止日期和时间");
    Assert(item.Kind == TodoItemKind.Todo && item.Date == placedOn, "截止时间应独立于类型和日历日期");
    Assert(TodoService.CountdownLabel(item, now) == "还剩 2 天 3 小时 15 分钟", "应按天、小时、分钟显示剩余时间");
    Assert(TodoService.BelongsToTodayList(item, now.Date.AddDays(5)), "有截止日期的未完成待办应持续留在今日列表");
    TodoService.SetDeadline(widget, item.Id, now.Date, new TimeOnly(10, 21));
    Assert(TodoService.CountdownLabel(item, now.AddSeconds(30)) == "不足 1 分钟", "不足一分钟不应提前显示到期");
    Assert(TodoService.CountdownLabel(item, now.AddMinutes(1)) == "已到期", "截止时刻应显示到期");
    Assert(TodoService.CountdownLabel(item, now.AddMinutes(2)) == "已过 1 分钟", "到期后应显示经过时间");
    Assert(TodoService.CountdownLabel(item, now.AddMinutes(-59)) == "还剩 1 小时", "整小时不应显示多余零值");
    TodoService.SetDeadline(widget, item.Id, now.Date.AddDays(1), new TimeOnly(0, 0));
    Assert(TodoService.CountdownLabel(item, now.Date.AddHours(23).AddMinutes(59)) == "还剩 1 分钟", "午夜截止应正确跨日");
    TodoService.SetDeadline(widget, item.Id, now.Date);
    Assert(TodoService.CountdownLabel(item, now) == "今天", "仅日期的目标应保持按天计算");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget], now) == 1, "跨日截止待办应计入今日未完成数");
    TodoService.SetCompleted(widget, item.Id, true);
    Assert(item.CountdownLabel is null, "完成后应隐藏倒计时");
    Assert(!TodoService.BelongsToTodayList(item, now), "完成的历史截止待办应留在所属日期");
    TodoService.SetCompleted(widget, item.Id, false);
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-deadline-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = new AppState { TodoWidgets = [widget] };
        TodoService.SetDeadline(widget, item.Id, now.Date.AddDays(1), new TimeOnly(16, 45));
        store.Save(state);
        var loaded = store.Load().TodoWidgets.Single().Items.Single();
        Assert(loaded.DeadlineDate == now.Date.AddDays(1) && loaded.DeadlineTime == new TimeOnly(16, 45), "截止日期和分钟应保存重载");
        TodoService.SetDeadline(widget, item.Id, null);
        store.Save(state);
        loaded = store.Load().TodoWidgets.Single().Items.Single();
        Assert(loaded.DeadlineDate is null && loaded.DeadlineTime is null && loaded.Date == placedOn,
            "清除截止日期后保存重载应仍为空且不影响日历日期");
        File.WriteAllText(store.StatePath, """
            { "SchemaVersion": 40, "TodoWidgets": [{ "Items": [
              { "Text": "旧倒数日", "Kind": 2, "Date": "2026-12-31T00:00:00" }
            ] }] }
            """);
        loaded = store.Load().TodoWidgets.Single().Items.Single();
        Assert(loaded.DeadlineDate == new DateTime(2026, 12, 31) && loaded.DeadlineTime is null,
            "v40 倒数日应迁移为原目标日期且不附加时间");
    }
    finally
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
    }
}

static void TestTodoPersistentAndCarryOver()
{
    var today = new DateTime(2026, 11, 25);
    var yesterday = today.AddDays(-1);
    var tomorrow = today.AddDays(1);
    var widget = new TodoWidgetState { CarryOverIncomplete = false };

    var pinned = TodoService.Add(widget, "买猫粮", yesterday);
    var plainPast = TodoService.Add(widget, "昨日未完成", yesterday);
    var future = TodoService.Add(widget, "下周安排", tomorrow);
    var pastEvent = TodoService.Add(widget, "昨日会议", yesterday);
    TodoService.SetKind(widget, pastEvent.Id, TodoItemKind.Event);

    Assert(!TodoService.BelongsToTodayList(pinned, today), "普通历史待办默认不进入今日列表");
    Assert(TodoService.SetPersistent(widget, pinned.Id, true), "应能将待办设为跨天常驻");
    Assert(!TodoService.SetPersistent(widget, pastEvent.Id, true), "行程不能设为跨天常驻");
    Assert(TodoService.BelongsToTodayList(pinned, today), "未完成的常驻待办应跨天留在今日列表");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget], today) == 1, "顶栏今日计数应包含未完成常驻待办");
    Assert(CardFoldSummaryRules.FormatTodoSummary(widget, today) == "1 项未完成", "折叠摘要应计入常驻待办");

    // 勾选完成后停止跨天保留，留在原日历日期。
    TodoService.SetCompleted(widget, pinned.Id, true);
    Assert(!TodoService.BelongsToTodayList(pinned, today), "完成的历史常驻待办不再留在今日列表");
    TodoService.SetCompleted(widget, pinned.Id, false);

    // 转为行程时自动清除常驻标记。
    TodoService.SetKind(widget, pinned.Id, TodoItemKind.Event);
    Assert(!pinned.IsPersistent, "转为行程后应清除常驻标记");
    TodoService.SetKind(widget, pinned.Id, TodoItemKind.Todo);
    TodoService.SetPersistent(widget, pinned.Id, true);

    // 卡片级“未完成待办跨天保留”开关：只顺延今天及之前的未完成待办，不影响未来日期与历史行程。
    widget.CarryOverIncomplete = true;
    Assert(TodoService.BelongsToTodayList(plainPast, today, widget.CarryOverIncomplete), "开启跨天保留后昨日未完成待办应留在今日列表");
    Assert(!TodoService.BelongsToTodayList(future, today, widget.CarryOverIncomplete), "未来日期的待办不应提前进入今日列表");
    Assert(!TodoService.BelongsToTodayList(pastEvent, today, widget.CarryOverIncomplete), "历史行程不应随待办跨天保留");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget], today) == 2, "开启跨天保留后顶栏计数应包含历史未完成待办");
    Assert(CardFoldSummaryRules.FormatTodoSummary(widget, today) == "2 项未完成", "开启跨天保留后折叠摘要应同步计入");

    TodoService.SetCompleted(widget, plainPast.Id, true);
    Assert(!TodoService.BelongsToTodayList(plainPast, today, widget.CarryOverIncomplete), "已完成的昨日待办不应继续跨天保留");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget], today) == 1, "完成后顶栏计数应立即减少");

    // 持久化往返与旧数据默认关闭。
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-persist-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 63, "TodoWidgets": [{ "Items": [{ "Text": "旧待办" }] }] }""");
        var migrated = store.Load();
        Assert(migrated.TodoWidgets[0].CarryOverIncomplete && !migrated.TodoWidgets[0].Items[0].IsPersistent,
            "缺少该字段的旧数据升级后跨天保留随新默认开启，单条常驻保持关闭");

        var saved = new AppState { TodoWidgets = [widget] };
        store.Save(saved);
        var reloaded = store.Load().TodoWidgets.Single();
        Assert(reloaded.CarryOverIncomplete
            && reloaded.Items.Single(x => x.Id == pinned.Id).IsPersistent
            && !reloaded.Items.Single(x => x.Id == plainPast.Id).IsPersistent,
            "跨天保留开关与单条常驻标记应在保存重载后保留");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestImageOrientationRules()
{
    Assert(ImageOrientationRules.FromExif(null).IsUpright && ImageOrientationRules.FromExif(1).IsUpright
        && ImageOrientationRules.FromExif(99).IsUpright, "缺失、正常或未知的方向不应旋转");
    Assert(ImageOrientationRules.FromExif(6) == new ImageOrientation(90, false, false), "方向 6 应顺时针转 90 度");
    Assert(ImageOrientationRules.FromExif(8) == new ImageOrientation(270, false, false), "方向 8 应顺时针转 270 度");
    Assert(ImageOrientationRules.FromExif(3) == new ImageOrientation(180, false, false), "方向 3 应转 180 度");
    Assert(ImageOrientationRules.FromExif(2).FlipHorizontal && ImageOrientationRules.FromExif(4).FlipVertical, "方向 2、4 应分别水平、垂直镜像");
    Assert(ImageOrientationRules.FromExif(5) == new ImageOrientation(270, true, false)
        && ImageOrientationRules.FromExif(7) == new ImageOrientation(90, true, false), "方向 5、7 应先镜像再旋转");

    Assert(ImageOrientationRules.ComputeDecodeDimensions(2400, 320, 1, 160, cropToSquare: true) == (null, 160),
        "宽横幅裁方缩略图应按短边高度解码，避免裁出模糊小方块");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(320, 2400, 1, 160, cropToSquare: true) == (160, null),
        "竖长图裁方缩略图应按短边宽度解码");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(4000, 1800, 6, 160, cropToSquare: true) == (null, 160),
        "手机 EXIF 6 竖拍图裁方应按原始短边解码到目标分辨率");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(4000, 1800, 6, 160, cropToSquare: false) == (null, 160),
        "非裁方 EXIF 6 竖拍图应限制旋转后的显示宽度");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(4000, 1800, 3, 160, cropToSquare: false) == (160, null),
        "180 度旋转不交换宽高轴，非裁方应限制原始宽度");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(20000, 100, 1, 160, cropToSquare: true) == (null, 100),
        "短边小于目标像素的长条图不应放大，且在像素预算内保持原始短边清晰度");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(50000, 1, 1, 160, cropToSquare: true) == (null, 1),
        "1 像素极窄长图应保持 1 像素短边而不被取整为 0");
    var capped = ImageOrientationRules.ComputeDecodeDimensions(500_000, 200, 1, 160, cropToSquare: true);
    Assert(capped.DecodePixelWidth is > 0 and < 500_000 && capped.DecodePixelHeight is null,
        "超过 16MP 解码预算的极端大图应按总像素预算安全封顶且只设置单轴");
    Assert(ImageOrientationRules.ComputeDecodeDimensions(2400, 320, 1, 0, cropToSquare: true) == (null, null)
        && ImageOrientationRules.ComputeDecodeDimensions(2400, 320, 1, -5, cropToSquare: false) == (null, null),
        "非法目标尺寸不得返回零或负的 WPF 解码参数");

    var rawBlock = "=C:=C:\\work\0USERNAME=alice\0SPLM_LICENSE_SERVER=28000@lic-new\0DOTNET_ROOT=D:\\dotnet10\0Path=C:\\Windows;D:\\jdk21\\bin\0\0";
    var parsedEnv = EnvironmentBlockRules.ParseUnicodeBlock(rawBlock.AsSpan());
    Assert(parsedEnv.Count == 4
        && !parsedEnv.ContainsKey("=C:")
        && parsedEnv["SPLM_LICENSE_SERVER"] == "28000@lic-new",
        "环境块解析应跳过驱动器伪变量并保留真实键值");
    var currentEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["USERNAME"] = "alice",
        ["SPLM_LICENSE_SERVER"] = "28000@lic-old",
        ["DOTNET_ROOT"] = "D:\\dotnet8",
        ["STALE_DELETED_VAR"] = "legacy",
        ["BINGLAN_PREVIEW_ISOLATED"] = "1",
        ["LOCALAPPDATA"] = "C:\\Users\\alice\\AppData\\Local"
    };
    var delta = EnvironmentBlockRules.ComputeDelta(currentEnv, parsedEnv);
    Assert(delta.Upserts.Any(pair => pair.Key == "SPLM_LICENSE_SERVER" && pair.Value == "28000@lic-new")
        && delta.Upserts.Any(pair => pair.Key == "DOTNET_ROOT" && pair.Value == "D:\\dotnet10")
        && delta.Upserts.Any(pair => pair.Key == "Path")
        && delta.Removals.Contains("STALE_DELETED_VAR", StringComparer.OrdinalIgnoreCase)
        && !delta.Removals.Contains("BINGLAN_PREVIEW_ISOLATED", StringComparer.OrdinalIgnoreCase)
        && !delta.Removals.Contains("LOCALAPPDATA", StringComparer.OrdinalIgnoreCase),
        "应用内更新重拉起全量同步应更新 DOTNET_ROOT 等开发变量、移除旧残留，并保留 BINGLAN_ 前缀与核心身份键");

    var previousOs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["USERNAME"] = "alice",
        ["DOTNET_ROOT"] = "D:\\dotnet8",
        ["REMOVED_IN_SETTINGS"] = "1",
        ["Path"] = "C:\\Windows"
    };
    var terminalProcessEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["USERNAME"] = "alice",
        ["DOTNET_ROOT"] = "D:\\dotnet8",
        ["REMOVED_IN_SETTINGS"] = "1",
        ["HTTPS_PROXY"] = "http://127.0.0.1:7890",
        ["Path"] = "D:\\custom-cli;C:\\Windows"
    };
    var nextOs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["USERNAME"] = "alice",
        ["DOTNET_ROOT"] = "D:\\dotnet10",
        ["Path"] = "C:\\Windows"
    };
    var incremental = EnvironmentBlockRules.ComputeIncrementalDelta(previousOs, nextOs, terminalProcessEnv);
    Assert(incremental.Upserts.Count == 1
        && incremental.Upserts[0].Key == "DOTNET_ROOT"
        && incremental.Upserts[0].Value == "D:\\dotnet10"
        && incremental.Removals.Count == 1
        && incremental.Removals[0] == "REMOVED_IN_SETTINGS",
        "运行期差量同步应保留父终端临时注入的 HTTPS_PROXY 与未变动的自定义 Path，只更新/删除系统实际变更的键");
    Assert(!EnvironmentBlockRules.ComputeDelta(currentEnv, new Dictionary<string, string>()).HasChanges
        && !EnvironmentBlockRules.ComputeIncrementalDelta(previousOs, new Dictionary<string, string>(), terminalProcessEnv).HasChanges,
        "空快照回退时不得误删现有进程环境变量");

    var fallbackLive = EnvironmentBlockRules.ComputeLiveBroadcastDelta(previousOsEnv: null, nextOs, terminalProcessEnv);
    Assert(fallbackLive.Upserts.Any(pair => pair.Key == "DOTNET_ROOT" && pair.Value == "D:\\dotnet10")
        && fallbackLive.Removals.Count == 0,
        "启动基线尚未就绪时收到环境变更广播应只做新增/更新，不得误删父终端注入的 HTTPS_PROXY");
}

static void TestFileBoxThumbnailRules()
{
    Assert(FileBoxThumbnailRules.ShouldDecode(".JPG", FileAttributes.Normal, 1024), "普通小图片应画缩略图");
    Assert(!FileBoxThumbnailRules.ShouldDecode(".jpg", FileAttributes.Offline, 1024), "云端占位文件不应为缩略图被下载");
    Assert(!FileBoxThumbnailRules.ShouldDecode(".png", (FileAttributes)0x400000, 1024), "按需下载的占位文件应保留系统图标");
    Assert(!FileBoxThumbnailRules.ShouldDecode(".png", FileAttributes.Normal, FileBoxThumbnailRules.MaximumBytes + 1), "超过大小上限的图片应保留系统图标");
    Assert(FileBoxThumbnailRules.ShouldDecode(".png", FileAttributes.Normal, FileBoxThumbnailRules.MaximumBytes), "正好等于上限的图片仍可画缩略图");
    Assert(!FileBoxThumbnailRules.ShouldDecode(".psd", FileAttributes.Normal, 1024)
        && !FileBoxThumbnailRules.ShouldDecode(".cr2", FileAttributes.Normal, 1024)
        && !FileBoxThumbnailRules.ShouldDecode(".svg", FileAttributes.Normal, 1024)
        && !FileBoxThumbnailRules.ShouldDecode(".docx", FileAttributes.Normal, 1024),
        "分层、相机原始、矢量和非图片格式应保留系统图标");
    Assert(!FileBoxThumbnailRules.ShouldDecode(".png", FileAttributes.Directory, 0)
        && !FileBoxThumbnailRules.ShouldDecode(".png", FileAttributes.Normal, 0),
        "文件夹和空文件不应取缩略图");
}

static void TestIconSizeLevels()
{
    Assert(IconSizeRules.LauncherIcon(IconSizeLevel.Standard) == 44d
        && IconSizeRules.LauncherTileWidth(IconSizeLevel.Standard) == 110d
        && IconSizeRules.LauncherTileHeight(IconSizeLevel.Standard) == 95d
        && IconSizeRules.FileBoxIcon(IconSizeLevel.Standard) == 43d
        && IconSizeRules.FileBoxTileMinWidth(IconSizeLevel.Standard) == 66d
        && IconSizeRules.FileBoxNameFontSize(IconSizeLevel.Standard) == 13d
        && IconSizeRules.FileBoxNameLineHeight(IconSizeLevel.Standard) == 16d,
        "标准档必须等于升级前的固定尺寸");
    foreach (var level in new[] { IconSizeLevel.Small, IconSizeLevel.Standard, IconSizeLevel.Large })
    {
        var nameSpace = IconSizeRules.FileBoxTileHeight(level) - IconSizeRules.FileBoxIconRow(level) - IconSizeRules.FileBoxTileChrome;
        Assert(nameSpace >= IconSizeRules.FileBoxNameLineHeight(level) * IconSizeRules.FileBoxNameMaxLines,
            $"文件盒 {level} 档格高应放得下两整行文件名，实际只有 {nameSpace}");
    }
    foreach (var pair in new (Func<IconSizeLevel, double> Size, string Name)[]
    {
        (IconSizeRules.LauncherIcon, "总览卡图标"), (IconSizeRules.LauncherTileWidth, "总览卡格宽"),
        (IconSizeRules.LauncherTileHeight, "总览卡格高"), (IconSizeRules.FileBoxIcon, "文件盒图标"),
        (IconSizeRules.FileBoxTileHeight, "文件盒格高"), (IconSizeRules.FileBoxTileMinWidth, "文件盒最小格宽"),
        (IconSizeRules.FileBoxNameFontSize, "文件盒文件名字号")
    })
    {
        Assert(pair.Size(IconSizeLevel.Small) < pair.Size(IconSizeLevel.Standard)
            && pair.Size(IconSizeLevel.Standard) < pair.Size(IconSizeLevel.Large),
            $"{pair.Name}应按 小 < 标准 < 大 递增");
    }
    Assert(IconSizeRules.LauncherIcon((IconSizeLevel)99) == 44d, "无效档位应回到标准");
    Assert(new FileBoxState().IconSize == IconSizeLevel.Standard && new LauncherPreferencesState().IconSize == IconSizeLevel.Standard,
        "图标大小默认应为标准档");

    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-iconsize-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        var state = new AppState();
        state.FileBoxes.Add(new FileBoxState { IconSize = IconSizeLevel.Large });
        state.LauncherPreferences.IconSize = IconSizeLevel.Small;
        store.Save(state);
        var reloaded = store.Load();
        Assert(reloaded.FileBoxes.Single().IconSize == IconSizeLevel.Large
            && reloaded.LauncherPreferences.IconSize == IconSizeLevel.Small,
            "图标大小应在保存重载后保留");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestTodoWeeklyReport()
{
    var monday = new DateTime(2026, 11, 30);
    var widget = new TodoWidgetState();
    TodoItemState Item(string text, DateTime? date, bool done, TodoItemKind kind = TodoItemKind.Todo, int order = 0) =>
        new() { Text = text, Date = date, IsCompleted = done, Kind = kind, Order = order };
    widget.Items =
    [
        Item("写方案", monday.AddDays(1), true, order: 1),
        Item("改  图\n表", monday, true, order: 0),
        Item("评审", monday.AddDays(2), false, order: 2),
        Item("上周遗留", monday.AddDays(-3), false, order: 3),
        Item("上周已完成", monday.AddDays(-3), true, order: 4),
        Item("下周事项", monday.AddDays(8), false, order: 5),
        Item("例会", monday.AddDays(1), false, TodoItemKind.Event, order: 6),
        Item("无日期旧数据", null, false, order: 7)
    ];

    var report = TodoReportRules.BuildWeeklyReport(widget, monday);
    var lines = report.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
    Assert(lines[0] == "# 周报（2026-11-30 ~ 2026-12-06）", "周报标题应含起止日期");
    Assert(lines.Contains("## 已完成（2）") && lines.Contains("## 未完成（1）") && lines.Contains("## 往期遗留（1）"),
        "周报应分已完成、未完成和往期遗留三段并带数量");
    Assert(lines.IndexOf("- 11-30 周一 改 图 表") < lines.IndexOf("- 12-01 周二 写方案"), "同一段内应按日期排序且文本折成单行");
    Assert(lines.Contains("- 12-02 周三 评审") && lines.Contains("- 11-27 周五 上周遗留"), "未完成与遗留应列出日期和星期");
    Assert(!report.Contains("下周事项") && !report.Contains("例会") && !report.Contains("无日期旧数据") && !report.Contains("上周已完成"),
        "未来日期、行程、无日期和往期已完成的条目不应进入周报");

    var empty = TodoReportRules.BuildWeeklyReport(new TodoWidgetState(), monday);
    Assert(empty.EndsWith("本周没有待办记录。", StringComparison.Ordinal), "没有记录时应给出空周提示");
    Assert(new TodoWidgetState().CarryOverIncomplete, "新待办卡片应默认开启未完成跨天保留");
}

static void TestLegacyTodoSampleMigration()
{
    var samplePath = Environment.GetEnvironmentVariable("BINGLAN_TODO_LEGACY_SAMPLE_PATH")!;
    Assert(File.Exists(samplePath), "真实待办副本迁移输入不存在");

    var original = JsonSerializer.Deserialize<AppState>(
        File.ReadAllText(samplePath),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidDataException("真实待办副本无法解析");
    var originalItems = original.TodoWidgets
        .SelectMany((widget, widgetIndex) => widget.Items.Select(item => (
            WidgetIndex: widgetIndex,
            item.Id,
            item.Text,
            item.IsCompleted,
            item.CreatedDate,
            item.CompletedDate,
            item.Date)))
        .ToList();
    var migrationDay = DateTime.Today;
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-legacy-sample-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        File.Copy(samplePath, Path.Combine(temp, "widgets.json"));
        var store = new LocalStateStore(temp);
        var migrated = store.Load();
        var migratedItems = migrated.TodoWidgets
            .SelectMany((widget, widgetIndex) => widget.Items.Select(item => (
                WidgetIndex: widgetIndex,
                item.Id,
                item.Text,
                item.IsCompleted,
                item.CreatedDate,
                item.CompletedDate,
                item.Date)))
            .ToList();

        Assert(migratedItems.Count == originalItems.Count, "迁移不得改变真实待办副本的任务总数");
        var migratedByIdentity = migratedItems.ToDictionary(item => (item.WidgetIndex, item.Id));
        foreach (var source in originalItems)
        {
            Assert(migratedByIdentity.TryGetValue((source.WidgetIndex, source.Id), out var migratedItem),
                "迁移后找不到原任务身份");
            Assert(
                migratedItem.Text == source.Text
                    && migratedItem.IsCompleted == source.IsCompleted
                    && migratedItem.CreatedDate == source.CreatedDate
                    && migratedItem.CompletedDate == source.CompletedDate,
                "迁移不得改写任务正文、完成状态或时间戳");

            var expectedDate = source.Date
                ?? source.CreatedDate?.Date
                ?? source.CompletedDate?.Date
                ?? migrationDay;
            Assert(migratedItem.Date == expectedDate,
                "迁移后的任务日期与原日期或时间戳归档规则不一致");
        }

        store.Save(migrated);
        var reloadedItems = store.Load().TodoWidgets
            .SelectMany((widget, widgetIndex) => widget.Items.Select(item => (
                WidgetIndex: widgetIndex,
                item.Id,
                item.Date)))
            .ToDictionary(item => (item.WidgetIndex, item.Id));
        Assert(
            migratedItems.All(item => reloadedItems.TryGetValue((item.WidgetIndex, item.Id), out var reloaded)
                && reloaded.Date == item.Date),
            "迁移日期落盘重载后不得漂移");

        var dateSummary = migratedItems
            .Select(item => item.Date?.ToString("yyyy-MM-dd") ?? "空")
            .Distinct()
            .OrderBy(date => date)
            .ToList();
        Console.WriteLine($"真实待办副本迁移核验：{migratedItems.Count} 条，日期 {string.Join(", ", dateSummary)}。");
    }
    finally
    {
        Console.WriteLine($"真实待办副本隔离核验目录：{temp}");
    }
}

static void TestLunarDayText()
{
    // 2026-02-17 是农历正月初一（春节），随后两天依次推算。
    Assert(LunarDayText.For(new DateTime(2026, 2, 17)) == "正月", "春节应显示月名正月");
    Assert(LunarDayText.For(new DateTime(2026, 2, 18)) == "初二", "春节次日应为初二");
    Assert(LunarDayText.For(new DateTime(2026, 3, 4)) == "十六", "春节后十五天应为正月十六");
    // 2025 年有闰六月，2025-07-25 为闰六月初一（外部可查证锚点）。
    Assert(LunarDayText.For(new DateTime(2025, 7, 25)) == "闰六月", "闰月初一应显示闰月月名");
    Assert(LunarDayText.For(new DateTime(2025, 7, 26)) == "初二", "闰月初二应显示日名");
    Assert(LunarDayText.For(new DateTime(1900, 1, 1)) == "", "历法范围外不应抛异常");
    Assert(LunarDayText.For(new DateTime(2150, 1, 1)) == "", "历法上限外不应抛异常");
}

static void TestTopBarTodayCount()
{
    var widget = new TodoWidgetState();
    var today = DateTime.Today;
    TodoService.Add(widget, "今日列表未完成");
    TodoService.Add(widget, "今日格子", today);
    TodoService.Add(widget, "明日格子", today.AddDays(1));
    var done = TodoService.Add(widget, "今日已完成", today);
    done.IsCompleted = true;
    Assert(TopBarModuleRules.CountIncompleteTodosToday([widget]) == 2,
        "顶栏应只统计今日周历日期的未完成待办");
    Assert(TopBarModuleRules.CountIncompleteTodosToday([]) == 0, "无待办卡计 0");
}

static void TestDesktopClassification()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-desktop-classify-{Guid.NewGuid():N}");
    var stateDirectory = Path.Combine(temp, "State");
    Directory.CreateDirectory(temp);

    try
    {
        var shortcut = Path.Combine(temp, "浏览器.lnk");
        var website = Path.Combine(temp, "工作台.url");
        var executable = Path.Combine(temp, "工具.exe");
        var folder = Path.Combine(temp, "项目资料");
        var document = Path.Combine(temp, "计划.docx");
        File.WriteAllText(shortcut, "shortcut");
        File.WriteAllText(website, "url");
        File.WriteAllText(executable, "executable");
        Directory.CreateDirectory(folder);
        File.WriteAllText(document, "document");

        var groups = FileMappingService.ClassifyDesktopEntries(
            [shortcut, website, executable, folder, document, shortcut, Path.Combine(temp, "missing")]);
        Assert(
            groups[DesktopGroupCategory.Applications]
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals([shortcut, website, executable]),
            "软件与快捷入口分类错误");
        Assert(groups[DesktopGroupCategory.Folders].SequenceEqual([folder]),
            "桌面文件夹分类错误");
        Assert(groups[DesktopGroupCategory.Files].SequenceEqual([document]),
            "桌面文件分类错误");

        var boxes = groups.Select(pair =>
        {
            var box = new FileBoxState { DesktopCategory = pair.Key };
            FileMappingService.AddExisting(box, pair.Value);
            return box;
        }).ToList();
        var store = new LocalStateStore(stateDirectory);
        store.Save(new AppState { FileBoxes = boxes });
        var restored = store.Load();

        Assert(restored.SchemaVersion == AppState.CurrentSchemaVersion, "分类状态未保存为当前 Schema");
        Assert(
            restored.FileBoxes.Select(box => box.DesktopCategory).ToHashSet()
                .SetEquals([
                    DesktopGroupCategory.Applications,
                    DesktopGroupCategory.Folders,
                    DesktopGroupCategory.Files
                ]),
            "分类盒身份重启后未恢复");
        Assert(File.Exists(shortcut) && File.Exists(website) && File.Exists(executable) &&
               Directory.Exists(folder) && File.Exists(document),
            "桌面分类不应移动或删除原文件");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestMappings()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-map-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var file = Path.Combine(temp, "示例.txt");
        File.WriteAllText(file, "test");
        var box = new FileBoxState();
        Assert(FileMappingService.AddExisting(box, [file, file]) == 1, "重复路径不应重复添加");
        Assert(File.Exists(file), "映射模式不应移动或删除原文件");
        Assert(FileMappingService.Remove(box, box.Items[0].Id), "映射应可移除");
        Assert(File.Exists(file), "移除映射不应删除原文件");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestDesktopGrouping()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-desktop-group-{Guid.NewGuid():N}");
    var userDesktop = Path.Combine(temp, "UserDesktop");
    var commonDesktop = Path.Combine(temp, "CommonDesktop");
    var stateDirectory = Path.Combine(temp, "State");
    Directory.CreateDirectory(userDesktop);
    Directory.CreateDirectory(commonDesktop);

    try
    {
        var textFile = Path.Combine(userDesktop, "Zeta.txt");
        var shortcut = Path.Combine(userDesktop, "Alpha.lnk");
        var folder = Path.Combine(userDesktop, "资料");
        var url = Path.Combine(commonDesktop, "Beta.url");
        File.WriteAllText(textFile, "桌面文档内容");
        File.WriteAllText(shortcut, "快捷方式占位内容");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "不应递归导入.txt"), "嵌套内容");
        File.WriteAllText(url, "URL 快捷方式内容");
        var hiddenDesktopFile = Path.Combine(userDesktop, "desktop.ini");
        File.WriteAllText(hiddenDesktopFile, "隐藏桌面配置");
        File.SetAttributes(
            hiddenDesktopFile,
            File.GetAttributes(hiddenDesktopFile) | FileAttributes.Hidden);
        var systemDesktopFile = Path.Combine(commonDesktop, "系统桌面配置.dat");
        File.WriteAllText(systemDesktopFile, "系统桌面配置");
        File.SetAttributes(
            systemDesktopFile,
            File.GetAttributes(systemDesktopFile) | FileAttributes.System);

        var originalFileContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [textFile] = File.ReadAllText(textFile),
            [shortcut] = File.ReadAllText(shortcut),
            [url] = File.ReadAllText(url)
        };
        var originalPaths = new[] { textFile, shortcut, folder, url }
            .Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var box = new FileBoxState();
        Assert(FileMappingService.AddExisting(box, [textFile]) == 1, "预置映射失败");
        var discovered = FileMappingService.EnumerateDirectChildren(
            [userDesktop, userDesktop, commonDesktop, Path.Combine(temp, "Missing")]);
        Assert(discovered.Count == 4, "桌面根目录去重或直接子项读取错误");
        Assert(
            !discovered.Contains(hiddenDesktopFile, StringComparer.OrdinalIgnoreCase),
            "隐藏桌面项目不应导入分组盒");
        Assert(
            !discovered.Contains(systemDesktopFile, StringComparer.OrdinalIgnoreCase),
            "系统桌面项目不应导入分组盒");
        Assert(FileMappingService.AddExisting(box, discovered) == 3, "已有桌面映射未正确去重");
        Assert(box.Items.Count == 4, "导入桌面项目后的映射总数错误");

        FileMappingService.Sort(box, FileMappingSortMode.Name);
        var nameOrder = box.Items.OrderBy(item => item.Order).Select(item => item.Path).ToArray();
        var expectedNameOrder = originalPaths
            .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert(nameOrder.SequenceEqual(expectedNameOrder), "按名称排序结果错误");

        FileMappingService.Sort(box, FileMappingSortMode.Type);
        var typeOrder = box.Items.OrderBy(item => item.Order).Select(item => item.Path).ToArray();
        Assert(typeOrder[0] == folder, "按类型排序应优先显示文件夹");
        Assert(
            typeOrder.Skip(1).Select(Path.GetExtension).SequenceEqual([".lnk", ".txt", ".url"]),
            "按类型排序未按扩展名分组");

        var last = box.Items.Single(item => item.Path == url);
        Assert(FileMappingService.Move(box, last.Id, -1), "手动顺序无法上移映射");
        var manualOrder = box.Items.OrderBy(item => item.Order).Select(item => item.Path).ToArray();
        FileMappingService.Sort(box, FileMappingSortMode.Manual);
        Assert(
            box.Items.OrderBy(item => item.Order).Select(item => item.Path).SequenceEqual(manualOrder),
            "选择手动顺序不应改写现有顺序");

        var store = new LocalStateStore(stateDirectory);
        store.Save(new AppState { FileBoxes = [box] });
        var restoredOrder = store.Load().FileBoxes.Single().Items
            .OrderBy(item => item.Order)
            .Select(item => item.Path);
        Assert(restoredOrder.SequenceEqual(manualOrder), "桌面分组排序重启后未保留");
        Assert(
            box.Items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(originalPaths),
            "导入或排序改变了映射路径");
        Assert(Directory.Exists(folder), "导入或排序删除了原文件夹");
        foreach (var (path, content) in originalFileContents)
        {
            Assert(File.Exists(path), $"导入或排序删除了原文件：{path}");
            Assert(File.ReadAllText(path) == content, $"导入或排序改变了原文件内容：{path}");
        }
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestPersistence()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-state-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = LocalStateStore.CreateDefault();
        var todo = state.TodoWidgets[0];
        todo.Title = "持久化测试";
        todo.Placement.Left = 123;
        todo.Placement.Top = 234;
        todo.Placement.Width = 345;
        todo.Placement.Height = 456;
        todo.CornerRadius = 3;
        todo.Appearance.BackgroundColor = "#C1D2E3";
        todo.Appearance.BackgroundOpacity = 0.45;
        todo.Appearance.HeaderColor = "#91A2B3";
        todo.Appearance.HeaderOpacity = 0.88;
        todo.Appearance.TextColor = "#FFFFFF";
        todo.Appearance.TitleFontFamily = "Segoe UI Variable Display";
        todo.Appearance.TitleFontBold = false;
        todo.Appearance.TitleFontItalic = true;
        var persisted = TodoService.Add(todo, "持久化任务");
        persisted.IsCompleted = true;
        var box = state.FileBoxes.Single();
        box.CornerRadius = 32;
        box.Appearance.BackgroundColor = "#D4E5F6";
        box.Appearance.BackgroundOpacity = 0.25;
        box.Appearance.TextColor = "#000000";
        box.Appearance.TitleFontFamily = "Microsoft JhengHei UI";
        box.Appearance.TitleFontBold = true;
        box.Appearance.TitleFontItalic = false;
        store.Save(state);

        var loaded = store.Load();
        var restored = loaded.TodoWidgets.Single();
        Assert(restored.Title == "持久化测试", "标题未恢复");
        Assert(restored.Placement.Left == 123 && restored.Placement.Height == 456, "位置或尺寸未恢复");
        Assert(restored.CornerRadius == 3, "待办圆角未恢复");
        Assert(
            restored.Appearance.BackgroundColor == "#C1D2E3" &&
            restored.Appearance.BackgroundOpacity == 0.45 &&
            restored.Appearance.HeaderColor == "#91A2B3" &&
            restored.Appearance.HeaderOpacity == 0.88 &&
            restored.Appearance.TextColor == "#FFFFFF" &&
            restored.Appearance.TitleFontFamily == "Segoe UI Variable Display" &&
            !restored.Appearance.TitleFontBold &&
            restored.Appearance.TitleFontItalic,
            "待办材质外观未恢复");
        Assert(loaded.FileBoxes.Single().CornerRadius == 32, "文件盒圆角未恢复");
        Assert(
            loaded.FileBoxes.Single().Appearance.BackgroundColor == "#D4E5F6" &&
            loaded.FileBoxes.Single().Appearance.BackgroundOpacity == 0.25 &&
            loaded.FileBoxes.Single().Appearance.TextColor == "#000000" &&
            loaded.FileBoxes.Single().Appearance.TitleFontFamily == "Microsoft JhengHei UI" &&
            loaded.FileBoxes.Single().Appearance.TitleFontBold &&
            !loaded.FileBoxes.Single().Appearance.TitleFontItalic,
            "文件盒材质外观未恢复");
        Assert(loaded.SchemaVersion == AppState.CurrentSchemaVersion, "状态版本未更新");
        Assert(restored.Items.Count == 1 && restored.Items[0].IsCompleted
            && restored.Items[0].Text == "持久化任务", "待办条目与完成状态未恢复");
        Assert(File.Exists(store.StatePath), "状态文件不存在");
        Assert(File.Exists(store.CreateBackup(loaded)), "备份未创建");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestLauncherEnabledPersistence()
{
    var temp = Directory.CreateTempSubdirectory("BingLan-launcher-enabled-");
    try
    {
        var store = new LocalStateStore(temp.FullName);
        Assert(store.Load().LauncherEnabled, "全新配置应启用启动面板");
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 52, "Dock": { "ShowLauncherButton": false } }""");
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion && state.LauncherEnabled
            && !state.Dock.ShowLauncherButton, "旧配置总开关应默认开启并保留关闭的 Dock 入口");
        state.LauncherEnabled = false;
        state.LauncherGroups.Add(new LauncherGroupState { Name = "保留分组" });
        state.LauncherAppearance.FollowCardLook = false;
        store.Save(state);
        var loaded = store.Load();
        Assert(!loaded.LauncherEnabled && !loaded.Dock.ShowLauncherButton
            && loaded.LauncherGroups.Single().Name == "保留分组" && !loaded.LauncherAppearance.FollowCardLook,
            "关闭总开关应保存，分组、外观与 Dock 偏好应保留");
        loaded.LauncherEnabled = true;
        store.Save(loaded);
        Assert(store.Load().LauncherEnabled && !store.Load().Dock.ShowLauncherButton,
            "重新启用应保留独立的 Dock 入口偏好");
        loaded.Dock.ShowLauncherButton = true;
        loaded.LauncherEnabled = false;
        store.Save(loaded);
        Assert(!store.Load().LauncherEnabled && store.Load().Dock.ShowLauncherButton,
            "总开关关闭不应改写已开启的 Dock 入口偏好");
    }
    finally
    {
        temp.Delete(recursive: true);
    }
}

static void TestLauncherAppearancePersistence()
{
    var temp = Directory.CreateTempSubdirectory("BingLan-launcher-");
    try
    {
        var store = new LocalStateStore(temp.FullName);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 48 }""");
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion
            && state.LauncherAppearance is { FollowCardLook: true, SurfaceOpacity: 0.46, CornerRadius: 24 }
            && state.LauncherAppearance.ResolveGlass(state.Style).Surface == "#75D8F3FF",
            "旧状态应使用默认的透色玻璃");

        state.LauncherAppearance.FollowCardLook = false;
        state.LauncherAppearance.SurfaceColor = "#beeeda";
        state.LauncherAppearance.SurfaceOpacity = 0.31;
        state.LauncherAppearance.CornerRadius = 8;
        store.Save(state);
        var saved = store.Load();
        Assert(saved.LauncherAppearance is
            { FollowCardLook: false, SurfaceColor: "#BEEEDA", SurfaceOpacity: 0.31, CornerRadius: 8 }
            && saved.LauncherAppearance.ResolveGlass(new DesktopStyleState { Glass = GlassMode.Dark }).Surface == "#4FBEEEDA",
            "自定义材质应在重启后恢复，并独立于全局外观");

        saved.LauncherAppearance.SurfaceColor = "bad";
        saved.LauncherAppearance.SurfaceOpacity = -0.5;
        saved.LauncherAppearance.CornerRadius = 90;
        Assert(saved.LauncherAppearance is
            { SurfaceColor: LauncherAppearanceState.DefaultSurfaceColor, SurfaceOpacity: 0.12, CornerRadius: 32 },
            "应规范化非法底色和越界数值");
    }
    finally
    {
        temp.Delete(recursive: true);
    }
}

static void TestLauncherGroupsPersistence()
{
    var temp = Directory.CreateTempSubdirectory("BingLan-launcher-groups-");
    try
    {
        var store = new LocalStateStore(temp.FullName);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 50 }""");
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion && state.LauncherGroups.Count == 0,
            "旧配置应迁移为空的启动面板分组");
        Assert(LauncherGroupRules.TryCreate(state.LauncherGroups, " 办公 ", out var office)
            && office!.Name == "办公", "新分组名称应去掉首尾空白");
        Assert(LauncherGroupRules.TryCreate(state.LauncherGroups, "Work", out var work), "应能新建第二个分组");
        Assert(!LauncherGroupRules.TryCreate(state.LauncherGroups, " work ", out _)
            && !LauncherGroupRules.TryCreate(state.LauncherGroups, "全部", out _),
            "重复名称与保留名称应拒绝");

        var file = new LauncherGroupMember("file:REPORT", @"C:\Reports\报告.docx", "报告");
        Assert(LauncherGroupRules.TryAdd(office!, file) && LauncherGroupRules.TryAdd(work!, file),
            "同一入口应能加入多个分组");
        Assert(!LauncherGroupRules.TryAdd(office!, file), "同组应按稳定键去重");
        Assert(LauncherGroupRules.TryAdd(work!, new LauncherGroupMember("app:WORK", FallbackPin: new DockPinnedApp
        {
            DisplayName = "办公工具",
            ExecutablePath = @"C:\Tools\Work.exe",
            Arguments = "--workspace Office",
            WorkingDirectory = @"C:\Work"
        })
        {
            ExtensionData = new() { ["FutureOption"] = JsonSerializer.SerializeToElement(42) }
        }), "分组应接收带有专用参数的应用入口");

        var officeId = office!.Id;
        var projectId = work!.Id;
        var groupList = state.LauncherGroups;
        store.Save(state);
        Assert(ReferenceEquals(state.LauncherGroups, groupList),
            "保存规范化应保留窗口持有的分组列表引用");
        var restored = store.Load();
        Assert(restored.LauncherGroups.Select(group => group.Id).SequenceEqual([officeId, projectId])
            && restored.LauncherGroups[1].Name == "Work"
            && restored.LauncherGroups.All(group => group.Members[0] == file)
            && restored.LauncherGroups[1].Members[1].FallbackPin is
                { Arguments: "--workspace Office", WorkingDirectory: @"C:\Work" },
            "分组标识、多组关联和搜索入口的回退路径应跨重启保留");
        Assert(restored.LauncherGroups[1].Members[1].ExtensionData?["FutureOption"].GetInt32() == 42,
            "总览卡分组成员的未知字段应随配置读写保留");
        Assert(LauncherGroupRules.Remove(restored.LauncherGroups[0], file.Key)
            && restored.LauncherGroups[1].Members[0] == file,
            "移出一个分组应保留其他组关联");
        store.Save(restored);
        Assert(store.Load().LauncherGroups[0].Members.Count == 0, "移出分组应保存");

        var repaired = LauncherGroupRules.Normalize(
        [
            new() { Id = Guid.Empty, Name = " 资料 ", Members = [file, file] },
            new() { Name = "资料", Members = [new("file:OTHER", @"C:\Reports\其他.txt", "其他")] },
            new() { Name = "其他组", Members = [new("")] }
        ]);
        Assert(repaired.Count == 2 && repaired[0].Id != Guid.Empty
            && repaired[0].Members.Count == 2 && repaired[1].Members.Count == 0,
            "规范化应修复空标识、合并重名组并清理重复及空成员键");

        var targetGroup = restored.LauncherGroups[1];
        Assert(!LauncherGroupRules.TryRename(restored.LauncherGroups, targetGroup.Id, "全部", out _),
            "重命名不能使用保留名称");
        Assert(!LauncherGroupRules.TryRename(restored.LauncherGroups, targetGroup.Id, restored.LauncherGroups[0].Name, out _),
            "重命名不能与其他分组重复");
        Assert(LauncherGroupRules.TryRename(restored.LauncherGroups, targetGroup.Id, " 文档资料 ", out var renamed)
            && renamed?.Name == "文档资料",
            "有效名称应完成重命名并保留成员");
        store.Save(restored);
        var afterRename = store.Load();
        Assert(afterRename.LauncherGroups[1].Name == "文档资料" && afterRename.LauncherGroups[1].Members.Count == 2,
            "重命名后的分组名称与成员应持久保留");

        Assert(!LauncherGroupRules.TryDelete(restored.LauncherGroups, Guid.NewGuid(), out _),
            "删除不存在的分组应返回失败");
        Assert(LauncherGroupRules.TryDelete(restored.LauncherGroups, targetGroup.Id, out var deleted)
            && deleted?.Id == targetGroup.Id && restored.LauncherGroups.Count == 1,
            "删除分组应仅移除指定组");
        store.Save(restored);
        Assert(store.Load().LauncherGroups.Count == 1, "删除分组应持久保留");
    }
    finally
    {
        temp.Delete(recursive: true);
    }
}

static void TestCornerRadiusMigration()
{
    var directTodo = new TodoWidgetState { CornerRadius = -1 };
    var directBox = new FileBoxState { CornerRadius = 100 };
    Assert(directTodo.CornerRadius == 0, "负圆角应钳制为 0");
    Assert(directBox.CornerRadius == 32, "过大圆角应钳制为 32");
    directTodo.CornerRadius = double.NaN;
    directBox.CornerRadius = double.PositiveInfinity;
    Assert(directTodo.CornerRadius == 12, "NaN 圆角应恢复默认值");
    Assert(directBox.CornerRadius == 12, "无限圆角应恢复默认值");

    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-migration-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 1,
              "TodoWidgets": [
                {
                  "Title": "旧待办",
                  "Placement": { "Left": 80, "Top": 80, "Width": 310, "Height": 360 },
                  "Items": []
                }
              ],
              "FileBoxes": [
                {
                  "Title": "旧文件盒",
                  "Placement": { "Left": 420, "Top": 80, "Width": 390, "Height": 330 },
                  "Items": []
                }
              ]
            }
            """);

        var migrated = store.Load();
        Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion,
            "v1 状态未迁移到当前版本");
        Assert(migrated.TodoWidgets.Single().CornerRadius == 12, "旧待办未获得默认圆角");
        Assert(migrated.FileBoxes.Single().CornerRadius == 12, "旧文件盒未获得默认圆角");
        Assert(
            migrated.TodoWidgets.Single().Placement.Left == 92 &&
            migrated.TodoWidgets.Single().Placement.Width == 286 &&
            migrated.FileBoxes.Single().Placement.Left == 432 &&
            migrated.FileBoxes.Single().Placement.Width == 366,
            "旧分层窗口几何未移除 12 DIP 阴影留白");

        store.Save(migrated);
        var backupPath = store.ListBackups().Single(path =>
            Path.GetFileName(path).StartsWith("widgets-before-migration-", StringComparison.Ordinal));
        Assert(File.Exists(backupPath), "迁移保存前未保留 v1 备份");
        using var backup = JsonDocument.Parse(File.ReadAllText(backupPath));
        Assert(
            backup.RootElement.GetProperty("SchemaVersion").GetInt32() == 1,
            "迁移备份不再是原始 v1 状态");
        using var currentBackup = JsonDocument.Parse(File.ReadAllText(store.StatePath + ".bak"));
        Assert(currentBackup.RootElement.GetProperty("SchemaVersion").GetInt32() == AppState.CurrentSchemaVersion,
            "上一份有效状态备份应使用当前格式");

        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 2,
              "TodoWidgets": [
                {
                  "Title": "中间版本",
                  "CornerRadius": 3,
                  "Placement": { "Left": 100, "Top": 100, "Width": 310, "Height": 360 },
                  "Items": []
                }
              ],
              "FileBoxes": []
            }
            """);
        var migratedV2 = store.Load();
        Assert(migratedV2.SchemaVersion == AppState.CurrentSchemaVersion,
            "v2 状态未迁移到当前版本");
        Assert(migratedV2.TodoWidgets.Single().CornerRadius == 3, "v2 圆角在几何迁移中丢失");
        Assert(
            migratedV2.TodoWidgets.Single().Placement.Left == 112 &&
            migratedV2.TodoWidgets.Single().Placement.Width == 286,
            "v2 状态未迁移旧阴影留白");

        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 2,
              "TodoWidgets": [
                {
                  "Title": "旧最小尺寸",
                  "Placement": { "Left": 40, "Top": 40, "Width": 250, "Height": 190 },
                  "Items": []
                }
              ],
              "FileBoxes": []
            }
            """);
        var migratedMinimum = store.Load().TodoWidgets.Single().Placement;
        Assert(
            migratedMinimum.Left == 52 &&
            migratedMinimum.Top == 52 &&
            migratedMinimum.Width == 226 &&
            migratedMinimum.Height == 166,
            "v2 最小尺寸迁移后没有保持原可见主体大小");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestAppearanceMigration()
{
    var appearance = new WidgetAppearanceState();
    Assert(appearance.BackgroundColor == "#FFFFFF", "主体颜色默认值错误");
    Assert(appearance.BackgroundOpacity == 0.66, "主体透明度默认值错误");
    Assert(appearance.HeaderColor == "#5B9BD5", "标题栏颜色默认值错误");
    Assert(appearance.HeaderOpacity == 0.97, "标题栏透明度默认值错误");
    Assert(appearance.TextColor == "#1E2B3C", "卡片文字颜色默认值错误");
    Assert(appearance.TitleFontFamily == "Microsoft YaHei UI", "标题字体默认值错误");
    Assert(appearance.TitleFontBold, "标题默认应为粗体");
    Assert(!appearance.TitleFontItalic, "标题默认不应为斜体");

    appearance.BackgroundColor = "#a1b2c3";
    appearance.HeaderColor = "#102aBc";
    appearance.TextColor = "#fFfFfF";
    Assert(appearance.BackgroundColor == "#A1B2C3", "主体颜色未规范为大写 #RRGGBB");
    Assert(appearance.HeaderColor == "#102ABC", "标题栏颜色未规范为大写 #RRGGBB");
    Assert(appearance.TextColor == "#FFFFFF", "文字颜色未规范为大写 #RRGGBB");

    appearance.BackgroundColor = "#12345";
    appearance.HeaderColor = "#GGGGGG";
    appearance.TextColor = "black";
    Assert(appearance.BackgroundColor == "#FFFFFF", "非法主体颜色未回退默认值");
    Assert(appearance.HeaderColor == "#5B9BD5", "非法标题栏颜色未回退默认值");
    Assert(appearance.TextColor == "#1E2B3C", "非法文字颜色未回退默认值");

    appearance.BackgroundOpacity = -0.1;
    appearance.HeaderOpacity = 1.1;
    Assert(
        appearance.BackgroundOpacity == WidgetAppearanceRules.MinimumBackgroundOpacity,
        "主体透明度未钳制到可拖动下限");
    Assert(appearance.HeaderOpacity == 1, "标题栏透明度未钳制到 1");
    appearance.BackgroundOpacity = double.NaN;
    appearance.HeaderOpacity = double.PositiveInfinity;
    Assert(appearance.BackgroundOpacity == 0.66, "NaN 主体透明度未回退默认值");
    Assert(appearance.HeaderOpacity == 0.97, "无限标题栏透明度未回退默认值");

    appearance.TitleFontFamily = "  Segoe UI Variable Display  ";
    Assert(appearance.TitleFontFamily == "Segoe UI Variable Display", "标题字体名未去除首尾空白");
    appearance.TitleFontFamily = "Bad\nFont";
    Assert(appearance.TitleFontFamily == "Microsoft YaHei UI", "含控制字符的标题字体名未回退默认值");
    appearance.TitleFontFamily = new string('A', WidgetAppearanceRules.MaximumTitleFontFamilyLength + 1);
    Assert(appearance.TitleFontFamily == "Microsoft YaHei UI", "过长标题字体名未回退默认值");

    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-appearance-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 3,
              "TodoWidgets": [
                {
                  "Title": "v3 待办",
                  "Placement": { "Left": 92, "Top": 92, "Width": 286, "Height": 336 },
                  "Items": []
                }
              ],
              "FileBoxes": [
                {
                  "Title": "v3 文件盒",
                  "Placement": { "Left": 432, "Top": 92, "Width": 366, "Height": 306 },
                  "Items": []
                }
              ]
            }
            """);

        var migrated = store.Load();
        var todo = migrated.TodoWidgets.Single();
        var box = migrated.FileBoxes.Single();
        Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion,
            "v3 状态未迁移到当前版本");
        Assert(
            todo.Appearance.BackgroundColor == "#FFFFFF" &&
            todo.Appearance.BackgroundOpacity == 0.66 &&
            todo.Appearance.HeaderColor == "#5B9BD5" &&
            todo.Appearance.HeaderOpacity == 0.97 &&
            todo.Appearance.TextColor == "#1E2B3C" &&
            todo.Appearance.TitleFontFamily == "Microsoft YaHei UI" &&
            todo.Appearance.TitleFontBold &&
            !todo.Appearance.TitleFontItalic,
            "v3 待办未获得 Pogget 材质默认值");
        Assert(
            box.Appearance.BackgroundColor == "#FFFFFF" &&
            box.Appearance.BackgroundOpacity == 0.66 &&
            box.Appearance.HeaderColor == "#5B9BD5" &&
            box.Appearance.HeaderOpacity == 0.97 &&
            box.Appearance.TextColor == "#1E2B3C" &&
            box.Appearance.TitleFontFamily == "Microsoft YaHei UI" &&
            box.Appearance.TitleFontBold &&
            !box.Appearance.TitleFontItalic,
            "v3 文件盒未获得 Pogget 材质默认值");
        Assert(
            todo.Placement.Left == 92 &&
            todo.Placement.Width == 286 &&
            box.Placement.Left == 432 &&
            box.Placement.Width == 366,
            "v3 外观迁移不应再次调整窗口几何");

        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 4,
              "TodoWidgets": [
                {
                  "Title": "v4 待办",
                  "Appearance": {
                    "BackgroundColor": "#C1D2E3",
                    "BackgroundOpacity": 0.45,
                    "HeaderColor": "#91A2B3",
                    "HeaderOpacity": 0.88
                  },
                  "Placement": { "Left": 177, "Top": 188, "Width": 299, "Height": 355 },
                  "Items": []
                }
              ],
              "FileBoxes": [
                {
                  "Title": "v4 文件盒",
                  "Appearance": {
                    "BackgroundColor": "#D4E5F6",
                    "BackgroundOpacity": 0.25,
                    "HeaderColor": "#8192A3",
                    "HeaderOpacity": 0.76
                  },
                  "Placement": { "Left": 511, "Top": 122, "Width": 377, "Height": 311 },
                  "Items": []
                }
              ]
            }
            """);

        var migratedV4 = store.Load();
        var todoV4 = migratedV4.TodoWidgets.Single();
        var boxV4 = migratedV4.FileBoxes.Single();
        Assert(migratedV4.SchemaVersion == AppState.CurrentSchemaVersion,
            "v4 状态未迁移到当前版本");
        Assert(
            todoV4.Appearance.TitleFontFamily == "Microsoft YaHei UI" &&
            todoV4.Appearance.TitleFontBold &&
            !todoV4.Appearance.TitleFontItalic &&
            boxV4.Appearance.TitleFontFamily == "Microsoft YaHei UI" &&
            boxV4.Appearance.TitleFontBold &&
            !boxV4.Appearance.TitleFontItalic,
            "v4 组件未获得标题字体默认值");
        Assert(
            todoV4.Appearance.BackgroundColor == "#C1D2E3" &&
            todoV4.Appearance.BackgroundOpacity == 0.45 &&
            boxV4.Appearance.HeaderColor == "#8192A3" &&
            boxV4.Appearance.HeaderOpacity == 0.76,
            "v4-v5 迁移改变了既有材质设置");
        Assert(
            todoV4.Placement.Left == 177 &&
            todoV4.Placement.Top == 188 &&
            todoV4.Placement.Width == 299 &&
            todoV4.Placement.Height == 355 &&
            boxV4.Placement.Left == 511 &&
            boxV4.Placement.Top == 122 &&
            boxV4.Placement.Width == 377 &&
            boxV4.Placement.Height == 311,
            "v4-v5 标题字体迁移不应再次调整窗口几何");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestNotePersistenceAndMigration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-note-migration-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 6,
              "TodoWidgets": [],
              "FileBoxes": []
            }
            """);

        var migrated = store.Load();
        Assert(
            migrated.SchemaVersion == AppState.CurrentSchemaVersion,
            "v6 状态未迁移到当前 Schema");
        Assert(migrated.NoteWidgets.Count == 0, "v6 状态不应凭空创建普通便签");
        Assert(migrated.InformationWidgets.Count == 0, "旧状态迁移不应凭空显示桌面信息");

        var note = NoteService.CreateDefaultWidget();
        note.Title = "迁移后的便签";
        NoteService.CommitContent(note, "第一行\r\n第二行");
        note.BodyTypography.FontSize = 18;
        note.BodyTypography.Color = "#10203a";
        note.BodyTypography.Bold = true;
        note.BodyTypography.Alignment = NoteBodyTextAlignment.Right;
        migrated.NoteWidgets.Add(note);
        store.Save(migrated);

        var restored = store.Load().NoteWidgets.Single();
        Assert(restored.Title == "迁移后的便签", "普通便签标题未持久化");
        Assert(restored.Content == "第一行\n第二行", "普通便签多行正文未持久化");
        Assert(
            restored.BodyTypography.FontSize == 18 &&
            restored.BodyTypography.Color == "#10203A" &&
            restored.BodyTypography.Bold &&
            restored.BodyTypography.Alignment == NoteBodyTextAlignment.Right,
            "普通便签正文排版未持久化");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestInformationPersistenceAndMigration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-information-migration-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 7,
              "TodoWidgets": [],
              "NoteWidgets": [],
              "FileBoxes": []
            }
            """);

        var migrated = store.Load();
        Assert(
            migrated.SchemaVersion == AppState.CurrentSchemaVersion,
            "v7 状态未迁移到当前 Schema");
        Assert(migrated.InformationWidgets.Count == 0, "v7 状态不应凭空显示桌面信息");

        var existing = JsonSerializer.Deserialize<InformationWidgetState>("""{"GreetingName":"小明"}""")!;
        Assert(existing.ShowTimeOfDayGreeting, "旧配置缺少开关时应继续显示时段问候");
        var information = new InformationWidgetState
        {
            Title = "  主屏信息  ",
            GreetingName = "  小明  ",
            ShowTimeOfDayGreeting = false,
            Use24HourClock = false,
            WeatherCity = "  北京  ",
            WeatherLatitude = 39.9,
            WeatherLongitude = 116.4,
            CornerRadius = 3
        };
        migrated.InformationWidgets.Add(information);
        store.Save(migrated);

        var restored = store.Load().InformationWidgets.Single();
        Assert(restored.Title == "主屏信息", "桌面信息标题未规范化或持久化");
        Assert(restored.GreetingName == "小明", "问候称呼未规范化或持久化");
        Assert(!restored.ShowTimeOfDayGreeting, "时段问候关闭状态未持久化");
        var noon = new DateTime(2026, 11, 27, 12, 0, 0);
        Assert(GreetingService.BuildGreeting(noon, existing.GreetingName, existing.ShowTimeOfDayGreeting) == "中午好，小明",
            "开启时应保留时段问候和称呼");
        Assert(Enumerable.Range(0, 24).All(hour =>
            GreetingService.BuildGreeting(noon.Date.AddHours(hour), "  小明  ", restored.ShowTimeOfDayGreeting) == "小明"),
            "关闭时全天只显示称呼");
        Assert(GreetingService.BuildGreeting(noon, "  ", restored.ShowTimeOfDayGreeting) == string.Empty,
            "关闭开关且未设置称呼时应显示空文本");
        Assert(!restored.Use24HourClock, "12/24 小时设置未持久化");
        Assert(
            restored.WeatherCity == "北京" &&
            restored.WeatherLatitude == 39.9 &&
            restored.WeatherLongitude == 116.4,
            "用户选择的天气城市与坐标未持久化");
        Assert(restored.CornerRadius == 3, "桌面信息圆角未持久化");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestDesktopExperiencePersistence()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-experience-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 9,
              "TodoWidgets": [],
              "NoteWidgets": [],
              "InformationWidgets": [],
              "FileBoxes": []
            }
            """);

        var migrated = store.Load();
        Assert(
            migrated.SchemaVersion == AppState.CurrentSchemaVersion,
            "v9 状态未迁移到当前 Schema");
        Assert(
            migrated.DesktopExperience.Components.Count ==
            DesktopExperienceRules.ComponentOrder.Count,
            "迁移后应补齐全部内置组件状态");
        Assert(
            migrated.DesktopExperience.GetComponent(DesktopComponentKind.TimeDate)
                .Appearance.TextColor == "#FFFFFF" &&
            migrated.DesktopExperience.GetComponent(DesktopComponentKind.Greeting)
                .Appearance.TextColor == "#FFFFFF",
            "旧默认时间/问候文字色未迁移为白色");

        migrated.DesktopExperience.ActivePreset = DesktopLayoutPreset.TransparentApple;
        migrated.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible = false;
        var audio = migrated.DesktopExperience
            .GetComponent(DesktopComponentKind.AudioVisualizer);
        audio.IsVisible = true;
        audio.FontScale = 9;
        store.Save(migrated);

        var restored = store.Load().DesktopExperience;
        Assert(
            restored.ActivePreset == DesktopLayoutPreset.TransparentApple,
            "布局预设未持久化");
        Assert(
            !restored.GetComponent(DesktopComponentKind.Todo).IsVisible &&
            restored.GetComponent(DesktopComponentKind.AudioVisualizer).IsVisible,
            "组件显示开关未持久化");
        Assert(
            restored.GetComponent(DesktopComponentKind.AudioVisualizer).FontScale ==
            DesktopExperienceRules.MaximumFontScale,
            "组件字号缩放未规范化");

        File.WriteAllText(
            store.StatePath,
            """
            {
              "SchemaVersion": 11,
              "TodoWidgets": [],
              "NoteWidgets": [],
              "InformationWidgets": [],
              "FileBoxes": [],
              "DesktopExperience": {
                "ActivePreset": 0,
                "IsLayoutEditing": false,
                "Components": [
                  { "Kind": 0, "Appearance": { "TextColor": "#FF3366" } },
                  { "Kind": 1, "Appearance": { "TextColor": "#243146" } }
                ]
              }
            }
            """);
        var custom = store.Load().DesktopExperience;
        Assert(
            custom.GetComponent(DesktopComponentKind.TimeDate)
                .Appearance.TextColor == "#FF3366",
            "v12 迁移不应覆盖用户自定义时间文字色");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestTrayOverflowBootstrap()
{
    var explorer = new TrayExplorerInstance(100, 10);
    TrayOverflowBootstrapDecision Decide(TrayExplorerInstance current, bool readable = false, bool? chevron = true,
        bool manual = false, bool readError = false, bool hidden = false, bool unmatched = false, bool? previousRetry = null) =>
        TrayOverflowBootstrapRules.Decide(current, readable, chevron, manual, readError, hidden, unmatched, previousRetry);

    foreach (var current in new[] { explorer, new TrayExplorerInstance(200, 20), explorer with { StartedUtcTicks = 20 } })
    foreach (var hidden in new[] { false, true })
    {
        Assert(Decide(current, hidden: hidden) == TrayOverflowBootstrapDecision.Attempt,
            "首次打开、刷新和 Explorer 重启后应自动补齐尚未读到的折叠区");
        Assert(Decide(current, readable: true, hidden: hidden, unmatched: true) == TrayOverflowBootstrapDecision.Attempt,
            "折叠区只返回部分按钮时应自动补齐新增的注册图标");
        Assert(Decide(current, readable: true, hidden: hidden) == TrayOverflowBootstrapDecision.Skip,
            "已有可读折叠区且无新增图标时不打扰");
        Assert(Decide(current, chevron: null, hidden: hidden) == (hidden
                ? TrayOverflowBootstrapDecision.Attempt : TrayOverflowBootstrapDecision.OfferRetry),
            "完全隐藏时即使注册清单不全也应先启用输入，再确认折叠区按钮");
        Assert(Decide(current, chevron: null, unmatched: true) == TrayOverflowBootstrapDecision.Attempt
            && Decide(current, chevron: null, readError: true) == TrayOverflowBootstrapDecision.Attempt,
            "探测失败但确认有隐藏图标缺失时，应交给补齐流程自行确认展开按钮");
        Assert(Decide(current, hidden: hidden, previousRetry: true) == TrayOverflowBootstrapDecision.OfferRetry
            && Decide(current, readable: true, hidden: hidden, unmatched: true, previousRetry: true)
                == TrayOverflowBootstrapDecision.OfferRetry, "同一批图标补齐失败后不能反复展开原生托盘");
        Assert(Decide(current, manual: true, hidden: hidden, previousRetry: true) == TrayOverflowBootstrapDecision.Attempt
            && Decide(current, readable: true, manual: true, hidden: hidden, unmatched: true, previousRetry: true)
                == TrayOverflowBootstrapDecision.Attempt, "手动加载也可补齐隐藏图标");
    }
    Assert(Decide(default) == TrayOverflowBootstrapDecision.Skip, "Explorer 不可用时不尝试");
    Assert(Decide(explorer, readable: true, manual: true) == TrayOverflowBootstrapDecision.Skip, "已有可读折叠区时只刷新");
    Assert(Decide(explorer, chevron: false) == TrayOverflowBootstrapDecision.Skip, "没有展开按钮时不提示重试");
    Assert(Decide(explorer, chevron: false, manual: true) == TrayOverflowBootstrapDecision.OfferRetry,
        "手动加载找不到按钮时保留手动入口");
    Assert(Decide(explorer, chevron: false, readError: true) == TrayOverflowBootstrapDecision.OfferRetry,
        "折叠区报告读取错误时保留手动入口");
    Assert(Decide(explorer, chevron: false, unmatched: true) == TrayOverflowBootstrapDecision.OfferRetry,
        "注册图标多于按钮但没有展开入口时保留重试");
    Assert(Decide(explorer, chevron: null, manual: true, hidden: true) == TrayOverflowBootstrapDecision.Attempt
        && Decide(explorer, chevron: null, unmatched: true, hidden: true) == TrayOverflowBootstrapDecision.Attempt
        && Decide(explorer, chevron: null, manual: true) == TrayOverflowBootstrapDecision.OfferRetry,
        "完全隐藏时，有注册图标缺失或手动重试可先启用输入再确认展开按钮");
    var live = Enumerable.Range(1, 10).Select(i => $"msaa.window.1.10.{i}").ToArray();
    var matched = live.Select(key => new[] { key }).ToArray();
    Assert(TrayOverflowBootstrapRules.PendingRegistrationKeys(live, matched[..5]).SequenceEqual(live[5..])
        && TrayOverflowBootstrapRules.PendingRegistrationKeys(live, matched[..9]).SequenceEqual(live[9..]),
        "折叠区只返回部分按钮时应仅记录缺失项，常显程序的启停不能触发重复展开");
    Assert(TrayOverflowBootstrapRules.PendingRegistrationKeys(live.Append(live[0]), matched).Length == 0,
        "十个注册图标均已匹配时，重复登记不能触发展开");
    matched[0] = ["stale-button"];
    Assert(TrayOverflowBootstrapRules.PendingRegistrationKeys(live, matched) is [var missing] && missing == live[0],
        "旧按钮和缺失图标数量相抵时，未匹配的注册身份仍应触发补齐");
    Assert(TrayOverflowBootstrapRules.PendingRegistrationKeys(["a", "b"], [["a", "b"], ["a"]]).Length == 0
        && TrayOverflowBootstrapRules.PendingRegistrationKeys(["a", "b"], [["a", "b"], ["a", "b"]]).Length == 0
        && TrayOverflowBootstrapRules.PendingRegistrationKeys(["a", "b"], [["a", "b"]]).Length == 1,
        "两个同名账户可对应两个按钮，但一个按钮只能覆盖一个注册身份");
    Assert(Decide(explorer, hidden: true, chevron: null, previousRetry: true) == TrayOverflowBootstrapDecision.OfferRetry,
        "完全隐藏时若在操作按钮前失败，同一批图标应等待手动重试");
    Assert(TrayOverflowBootstrapRules.IsOverflowReadable(true, false), "无读取错误的现有折叠区可用");
    Assert(!TrayOverflowBootstrapRules.IsOverflowReadable(true, true), "仍有可用条目的部分读取失败也应报告");
    Assert(!TrayOverflowBootstrapRules.IsOverflowReadable(false, false), "只有折叠区窗口而没有可操作按钮时仍需补齐");

    Assert(TrayOverflowBootstrapRules.WasInterrupted("focus-changed")
        && TrayOverflowBootstrapRules.WasInterrupted("cancelled") && TrayOverflowBootstrapRules.WasInterrupted("busy")
        && TrayOverflowBootstrapRules.WasInterrupted("search-timeout")
        && !TrayOverflowBootstrapRules.WasInterrupted("button-missing"),
        "切换应用、主动中断或查找展开按钮超时后，下次打开仍可自动补齐。找不到按钮时保留手动重试");
    Assert(TrayOverflowBootstrapRules.ShouldForgetAttempt("search-timeout", 1)
        && TrayOverflowBootstrapRules.ShouldForgetAttempt("search-timeout", 2)
        && !TrayOverflowBootstrapRules.ShouldForgetAttempt("search-timeout", 3)
        && TrayOverflowBootstrapRules.ShouldForgetAttempt("focus-changed", 3)
        && !TrayOverflowBootstrapRules.ShouldForgetAttempt("button-missing", 1),
        "连续三次查找超时后应改为手动重试，避免每次打开面板都等待");
    Assert(!TrayOverflowBootstrapRules.NeedsRetry(true, true, true, "opened", true), "按钮已齐时不因同名账户误报失败");
    Assert(!TrayOverflowBootstrapRules.NeedsRetry(true, true, true, "pending", false)
        && !TrayOverflowBootstrapRules.NeedsRetry(true, true, true, "toggle-unconfirmed", false)
        && TrayOverflowBootstrapRules.NeedsRetry(true, true, true, "pending", true),
        "展开调用返回慢时，仅在重读确认注册项均已显示后才算成功");
    foreach (var failure in new[] { "button-missing", "search-timeout", "taskbar-unavailable", "rejected" })
        Assert(TrayOverflowBootstrapRules.NeedsRetry(true, true, true, failure, false),
            $"按钮已齐但手动加载失败时，{failure} 应保留重试入口");
    Assert(TrayOverflowBootstrapRules.NeedsRetry(true, true, true, "toggle-unconfirmed", false, hasUnresolvedArtwork: true)
        && TrayOverflowBootstrapRules.NeedsRetry(true, true, true, "pending", false, hasUnresolvedArtwork: true),
        "操作未确认且缩略图仍有缺失时应允许手动重试");
    Assert(TrayOverflowBootstrapRules.NeedsRetry(false, true, true, "opened", false), "未确认收起时提供重试");
    Assert(TrayOverflowBootstrapRules.NeedsRetry(true, true, false, "opened", false), "折叠区仍不可读时提供重试");
    Assert(TrayOverflowBootstrapRules.NeedsRetry(true, false, true, "opened", false), "不能把新 Explorer 的结果算作本次成功");

    Assert(TrayOverflowBootstrapRules.CanRestoreFocus(1, 1, false, false), "冰蓝面板持有焦点时可恢复键盘焦点");
    Assert(TrayOverflowBootstrapRules.CanRestoreFocus(1, 2, true, false), "原生托盘持有焦点时可交还");
    Assert(!TrayOverflowBootstrapRules.CanRestoreFocus(1, 2, false, false), "其他应用持有焦点时不抢回");
    Assert(!TrayOverflowBootstrapRules.CanRestoreFocus(1, 2, true, true), "用户已切走时不抢回");
    Assert(!TrayOverflowBootstrapRules.CanRestoreFocus(0, 2, true, false), "面板已关闭时不抢回");

    var verified = new TrayOverflowAttempt(explorer, live[..2].ToHashSet(StringComparer.Ordinal), NeedsRetry: false);
    Assert(verified.Covers(explorer, live[..2], false) && verified.Covers(explorer, live[..1], false)
        && Decide(explorer, readable: true, unmatched: true, previousRetry: verified.NeedsRetry) == TrayOverflowBootstrapDecision.Skip
        && Decide(explorer, chevron: null, hidden: true, previousRetry: false) == TrayOverflowBootstrapDecision.Skip,
        "重读后仅身份不明、待确认项减少或确认没有折叠图标时不再展开或误报重试");
    Assert(!verified.Covers(explorer, live[..3], false) && !verified.Covers(explorer, live[..2], true)
        && !verified.Covers(explorer with { ProcessId = 200 }, live[..1], false)
        && !verified.Covers(explorer with { StartedUtcTicks = 20 }, live[..1], false),
        "新增身份、按钮减少、Explorer 重启或复用进程号时允许再次自动补齐");
}

static void TestTrayButtonRules()
{
    Assert(TrayButtonRules.UseClassicTray(22000, 42, 42, 42, 0, 0),
        "Win11 21H2 常显区可以识别传统工具栏，折叠区无需事先展开");
    Assert(TrayButtonRules.UseClassicTray(22621, 42, 42, 0, 42, 0),
        "仅折叠区能确认传统工具栏时仍可识别");
    Assert(!TrayButtonRules.UseClassicTray(22000, 42, 42, 0, 0, 0)
        && !TrayButtonRules.UseClassicTray(26300, 42, 42, 0, 0, 42)
        && !TrayButtonRules.UseClassicTray(22621, 42, 42, 42, 0, 42),
        "缺少传统工具栏证据或已有 XAML 折叠区时保留冰蓝面板");
    Assert(!TrayButtonRules.UseClassicTray(22000, 0, 0, 0, 0, 0)
        && !TrayButtonRules.UseClassicTray(22000, 42, 54, 54, 54, 0)
        && !TrayButtonRules.UseClassicTray(22000, 42, 42, 54, 54, 0)
        && TrayButtonRules.UseClassicTray(19045, 0, 0, 0, 0, 0),
        "Win11 资源管理器重启或其他进程的同名控件不能触发切换，Win10 保留原生入口");
    Assert(TrayButtonRules.LeftClickSurface(canShowTrayPanel: true, classicTray: false) == TrayButtonSurface.TrayPanel,
        "支持冰蓝面板时，左键统一显示常显和隐藏图标");
    Assert(TrayButtonRules.LeftClickSurface(canShowTrayPanel: true,
        classicTray: TrayButtonRules.UseClassicTray(22000, 42, 42, 42, 42, 0)) == TrayButtonSurface.ClassicPanel,
        "Win11 x64 传统托盘的左键入口也应打开冰蓝面板");
    Assert(TrayButtonRules.LeftClickSurface(canShowTrayPanel: false, classicTray: false) == TrayButtonSurface.NativeOverflow
        && TrayButtonRules.LeftClickSurface(canShowTrayPanel: false, classicTray: true) == TrayButtonSurface.NativeOverflow,
        "Win10 和不支持冰蓝面板的架构仍走原生入口");
}

static void TestClassicTrayArtwork()
{
    var icons = new ClassicTrayArtworkIndex();
    icons.Add("QQ", "qq");
    icons.Add("QQ", "qq");
    icons.Add("Snipaste", "capture");
    icons.Add("GCC", "control-center");
    icons.Add("ToDesk", "remote");
    icons.Add("华为控制中心", "control");
    Assert(icons.Find("QQ: 12345") == "qq" && icons.Find("QQ：67890\r\n新消息") == "qq"
        && icons.Find("腾讯QQ（在线）") == "qq", "账号和状态后缀应通过已知应用别名识别");
    Assert(icons.Find("Snipaste 2.9.2") == "capture" && icons.Find("Snipaste v2.9.2 #100") == "capture"
        && icons.Find("GCC Ver24.06.20.01") == "control-center"
        && icons.Find("todesk\n在线") == "remote" && icons.Find(" 华为控制中心 ") == "control",
        "首行、大小写和版本号应兼容");
    Assert(icons.Find("QQ音乐") is null && icons.Find("QQ 浏览器") is null
        && icons.Find("ToDesk Lite") is null && icons.Find("Snipaste 2") is null
        && icons.Find("华为") is null, "不能按普通前缀或相似名称套用应用图标");
    icons.Add("Snipaste", "other");
    icons.Add("Snipaste", "capture");
    Assert(icons.Find("Snipaste") is null && icons.Find("Snipaste 2.9.2") is null,
        "不同应用同名时，不能取先出现的图标");
}

static void TestTrayArtworkMatching()
{
    Assert(TrayArtworkMatchRules.IsMissingName("  ") && TrayArtworkMatchRules.IsMissingName("未命名")
        && !TrayArtworkMatchRules.IsMissingName("QQ（在线）")
        && !TrayArtworkMatchRules.IsMissingName("未命名文档 - WPS"),
        "仅空名称和占位符需要补齐，保留实际托盘提示");
    Assert(TrayArtworkMatchRules.ApplicationLabel("QQNT.exe", "Electron", "") == "QQ"
        && TrayArtworkMatchRules.ApplicationLabel("QQ.exe", "", "腾讯QQ") == "QQ"
        && TrayArtworkMatchRules.ApplicationLabel("wps.exe", "未命名", "WPS Writer") == "WPS 文字"
        && TrayArtworkMatchRules.ApplicationLabel("wpsoffice.exe", "", "") == "WPS Office"
        && TrayArtworkMatchRules.ApplicationLabel("et.exe", "Other Editor", "") == "Other Editor"
        && TrayArtworkMatchRules.ApplicationLabel("unknown.exe", "", "") == "unknown",
        "已确认应用归属的空名称托盘图标使用产品、文件说明或可执行文件名");

    int Score(string current, string regTooltip, string app, string? product = null, string? desc = null,
        string[]? aliases = null, string[]? windowTitles = null)
    {
        var full = TrayArtworkMatchRules.Normalize(current);
        var first = TrayArtworkMatchRules.Normalize(TrayArtworkMatchRules.FirstLine(current));
        var regFull = TrayArtworkMatchRules.Normalize(regTooltip);
        var regFirst = TrayArtworkMatchRules.Normalize(TrayArtworkMatchRules.FirstLine(regTooltip));
        return TrayArtworkMatchRules.MatchLabel(full, first, regFull, regFirst, app, product, desc, aliases, windowTitles);
    }

    Assert(Score("酷狗音乐 - 周杰伦 - 晴天", "酷狗音乐", "KuGou") >= 3,
        "动态播放后缀的中文托盘提示应命中前缀匹配");
    Assert(Score("酷狗音乐 - 歌曲B", "酷狗音乐 - 歌曲A", "KuGou") >= 3,
        "不同动态后缀的同名应用应按首段产品名匹配");
    Assert(Score("微信\n有新消息", "微信", "Weixin") >= 4,
        "2 字中文名称在多行提示变化时应保持首行精确匹配");
    Assert(Score("酷狗音乐 - 晴天", "", "KuGou", product: "酷狗音乐") >= 2,
        "缺少初始提示时应能通过 PE ProductName 匹配中文应用");
    Assert(Score("Windows 安全中心 - 无需操作", "", "SecurityHealthSystray", desc: "Windows 安全中心") >= 2,
        "应能通过 PE FileDescription 匹配系统托盘应用");
    Assert(Score("QQ\n昵称", "", "QQ") >= 1
        && Score("WPS Office - 已登录", "", "wps", product: "WPS Office") >= 2,
        "短可执行文件名 QQ 和 WPS 不应被长度阈值拦截");
    Assert(Score("QQ音乐", "", "QQ") == 0
        && Score("网易云音乐助手", "网易云音乐", "cloudmusic") == 0,
        "短名与中文前缀匹配必须遵守词边界，不能误匹配其他应用");

    // 剥离版本/位数/客户端后缀与本地化别名匹配
    Assert(TrayArtworkMatchRules.StripMetadataSuffixes("向日葵远程控制64位") == "向日葵远程控制"
        && TrayArtworkMatchRules.StripMetadataSuffixes("联想电脑管家防护中心") == "联想电脑管家"
        && TrayArtworkMatchRules.StripMetadataSuffixes("Battle.net Launcher") == "Battle.net"
        && TrayArtworkMatchRules.StripMetadataSuffixes("Telegram Desktop") == "Telegram"
        && TrayArtworkMatchRules.StripMetadataSuffixes("App (x64)") == "App"
        && TrayArtworkMatchRules.StripMetadataSuffixes("Clash Verge 2.5.10") == "Clash Verge",
        "元数据后缀剥离应去掉位数、版本与壳层修饰并保留核心产品名");

    Assert(Score("战网", "", "Battle.net", product: "Battle.net", desc: "Battle\u2024net", aliases: ["暴雪战网"]) == 1,
        "缺少初始提示的战网应能通过卸载项显示名“暴雪战网”命中简洁中文品牌匹配");
    Assert(Score("Battle.net", "", "Battle.net", desc: "Battle\u2024net") >= 2,
        "Unicode 单点连接符应规范化为普通点号后再匹配");
    Assert(Score("飞书", "", "Feishu", product: "Feishu", aliases: ["飞书"]) >= 2
        && Score("夸克", "", "quark", product: "Quark", aliases: ["夸克"]) >= 2
        && Score("向日葵远程控制", "", "AweSun", product: "AweSun", aliases: ["向日葵远程控制64位"]) >= 2
        && Score("向日葵", "", "AweSun", product: "AweSun", aliases: ["向日葵远程控制64位"]) == 1
        && Score("联想电脑管家", "", "LenovoTray", product: "联想电脑管家防护中心") >= 2,
        "MuiCache、卸载注册表与 PE 修饰后缀应能为英文可执行文件补齐中文托盘匹配");
    Assert(Score("管家", "", "LenovoTray", product: "联想电脑管家") == 0
        && Score("助手", "", "SomeTool", aliases: ["某应用助手"]) == 0,
        "通用中文泛词不得触发简洁品牌子串匹配");
    Assert(Score("微信", "", "Weixin", aliases: ["微信"]) > Score("微信", "", "WXWork", aliases: ["企业微信"]),
        "精确中文别名得分必须高于带前缀的简洁品牌匹配");

    // 实时在线图标优先于历史离线注册表项，但提权应用的精确提示仍可胜过无关弱匹配
    var liveBeatsStale = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 3, IsLocated: false, IsRunning: false, PathExists: false),
        new TrayMatchCandidate(1, Score: 1, IsLocated: true, IsRunning: true, PathExists: true)
    ]);
    Assert(liveBeatsStale is [1], "实时在线托盘图标应优先于历史离线模糊匹配");

    var liveStrongBeatsDeadExact = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 4, IsLocated: false, IsRunning: false, PathExists: false),
        new TrayMatchCandidate(1, Score: 2, IsLocated: true, IsRunning: true, PathExists: true)
    ]);
    Assert(liveStrongBeatsDeadExact is [1], "实时在线图标命中精确别名时应优先于已卸载历史记录");

    var runningExactBeatsLocatedAlias = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 2, IsLocated: true, IsRunning: true, PathExists: true),
        new TrayMatchCandidate(1, Score: 5, IsLocated: false, IsRunning: true, PathExists: true)
    ]);
    Assert(runningExactBeatsLocatedAlias is [1], "运行中应用的完整提示精确匹配应胜过另一已定位应用的低分元信息匹配");

    var locatedTieBreak = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 2, IsLocated: false, IsRunning: true, PathExists: true),
        new TrayMatchCandidate(1, Score: 2, IsLocated: true, IsRunning: true, PathExists: true)
    ]);
    Assert(locatedTieBreak is [1], "同分实时在线候选中，已定位注册项应优先于未定位运行项");

    var elevatedExactBeatsWeakLive = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 5, IsLocated: false, IsRunning: false, PathExists: true),
        new TrayMatchCandidate(1, Score: 1, IsLocated: true, IsRunning: true, PathExists: true)
    ]);
    Assert(elevatedExactBeatsWeakLive is [0], "未枚举到进程的提权应用命中完整提示时应胜过无关弱匹配");

    var probeCount = 0;
    var liveSkippedProbe = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 3, IsLocated: false, IsRunning: false, PathExists: false),
        new TrayMatchCandidate(1, Score: 2, IsLocated: true, IsRunning: true, PathExists: true)
    ], _ => { probeCount++; return true; });
    Assert(liveSkippedProbe is [1] && probeCount == 0,
        "在线命中时不得对离线历史候选执行同步文件存在探测");

    var existingBeatsMissing = TrayArtworkMatchRules.SelectBestCandidateIndices([
        new TrayMatchCandidate(0, Score: 4, IsLocated: false, IsRunning: false, PathExists: false),
        new TrayMatchCandidate(1, Score: 4, IsLocated: false, IsRunning: false, PathExists: false)
    ], index => index == 1);
    Assert(existingBeatsMissing is [1], "离线同分候选应惰性探测本地路径并优先保留存在可执行文件的记录");

    Assert(TrayArtworkMatchRules.MatchesSameAppLabel("网易云音乐 - 晴天", "网易云音乐 - 稻香")
        && !TrayArtworkMatchRules.MatchesSameAppLabel("战网", "联想电脑管家")
        && !TrayArtworkMatchRules.MatchesSameAppLabel("", "战网")
        && !TrayArtworkMatchRules.MatchesSameAppLabel("战网", ""),
        "折叠区缓存绑定应允许同应用动态后缀并拦截容器复用或空标签失配");

    Assert(TrayArtworkMatchRules.IsKnownSystemGlyphLabel("蓝牙设备")
        && TrayArtworkMatchRules.IsKnownSystemGlyphLabel("Bluetooth Devices")
        && TrayArtworkMatchRules.IsKnownSystemGlyphLabel("安全删除硬件并弹出媒体")
        && TrayArtworkMatchRules.IsKnownSystemGlyphLabel("Windows 安全中心 - 无需操作")
        && !TrayArtworkMatchRules.IsKnownSystemGlyphLabel("")
        && !TrayArtworkMatchRules.IsKnownSystemGlyphLabel("战网"),
        "系统内建字形判定应只涵盖已知系统图标，不误伤普通应用");

    // 绿色/便携软件通过隐藏主窗口标题匹配，并过滤浏览器/框架噪声标题
    Assert(TrayArtworkMatchRules.IsMultiDocumentProcessName("msedge.exe")
        && TrayArtworkMatchRules.IsMultiDocumentProcessName("Code.exe")
        && !TrayArtworkMatchRules.IsMultiDocumentProcessName("Battle.net.exe")
        && !TrayArtworkMatchRules.IsMultiDocumentProcessName("green_tool.exe"),
        "应排除浏览器和编辑器等多文档进程，防止网页/文档标题干扰托盘匹配");
    Assert(TrayArtworkMatchRules.IsUsableProcessWindowTitle("战网")
        && TrayArtworkMatchRules.IsUsableProcessWindowTitle("绿色同步工具 - 就绪")
        && !TrayArtworkMatchRules.IsUsableProcessWindowTitle("Default IME")
        && !TrayArtworkMatchRules.IsUsableProcessWindowTitle("GDI+ Window (app)")
        && !TrayArtworkMatchRules.IsUsableProcessWindowTitle("Qt5QWindowIcon")
        && !TrayArtworkMatchRules.IsUsableProcessWindowTitle("https://example.com/page")
        && !TrayArtworkMatchRules.IsUsableProcessWindowTitle(@"C:\Users\demo\file.txt")
        && !TrayArtworkMatchRules.IsUsableProcessWindowTitle(new string('字', 50)),
        "应过滤框架噪声窗口、网址、路径和超长文档标题");
    Assert(Score("绿色同步工具", "", "syncd", windowTitles: ["绿色同步工具"]) == 2
        && Score("绿色同步工具 - 同步中", "", "syncd", windowTitles: ["绿色同步工具"]) == 1
        && Score("同步工具", "", "syncd", windowTitles: ["绿色同步工具"]) == 0
        && Score("Default IME", "", "syncd", windowTitles: ["Default IME"]) == 0,
        "托盘进程隐藏主窗口标题应只允许精确或带边界前缀匹配，且忽略框架噪声标题");

    // 冰蓝与 QQ 托盘图标应绕过 Windows 11 注册表陈旧/未登录态的 IconSnapshot，改用当前品牌图标或目标 exe 图标资源。
    const string installedBingLan = @"C:\Users\demo\AppData\Local\Programs\BingLan\BingLan.exe";
    const string previewBingLan = @"C:\Users\demo\AppData\Local\BingLan-Preview\abc\BingLan.exe";
    const string qqExe = @"D:\App\QQ\QQ.exe";
    const string weixinExe = @"D:\App\Weixin\Weixin.exe";
    Assert(TrayArtworkMatchRules.IsBingLanExecutablePath(installedBingLan)
        && TrayArtworkMatchRules.IsBingLanExecutablePath(previewBingLan)
        && !TrayArtworkMatchRules.IsBingLanExecutablePath(qqExe)
        && !TrayArtworkMatchRules.IsBingLanExecutablePath(""),
        "IsBingLanExecutablePath 应仅识别 BingLan.exe");
    Assert(TrayArtworkMatchRules.PrefersExecutableResourceArtwork(installedBingLan)
        && TrayArtworkMatchRules.PrefersExecutableResourceArtwork(qqExe)
        && TrayArtworkMatchRules.PrefersExecutableResourceArtwork(@"D:\App\QQ\QQNT.exe")
        && !TrayArtworkMatchRules.PrefersExecutableResourceArtwork(weixinExe)
        && !TrayArtworkMatchRules.PrefersExecutableResourceArtwork(""),
        "仅应对 BingLan 与 QQ/QQNT 绕过陈旧注册表快照，不误伤微信等其他应用");
    Assert(TrayArtworkMatchRules.ResolveLiveArtworkPreference(1234, 1234, installedBingLan, [weixinExe])
        == LiveTrayArtworkPreference.CurrentAppBrand,
        "命中当前进程 PID 时应直接使用当前应用品牌图标");
    Assert(TrayArtworkMatchRules.ResolveLiveArtworkPreference(0, 1234, installedBingLan, [installedBingLan])
        == LiveTrayArtworkPreference.CurrentAppBrand,
        "折叠区仅按提示匹配到当前安装路径的 BingLan.exe 时应直接使用当前应用品牌图标");
    Assert(TrayArtworkMatchRules.ResolveLiveArtworkPreference(5678, 1234, previewBingLan, [installedBingLan])
        == LiveTrayArtworkPreference.ExecutableResource,
        "预览版读取正式版 BingLan.exe 托盘项时应优先读取目标 exe 的实时图标资源而非陈旧快照");
    Assert(TrayArtworkMatchRules.ResolveLiveArtworkPreference(9001, 1234, installedBingLan, [qqExe])
        == LiveTrayArtworkPreference.ExecutableResource,
        "QQ 应绕过启动未登录时的黑白注册表快照，改读 QQ.exe 的彩色图标资源");
    Assert(TrayArtworkMatchRules.ResolveLiveArtworkPreference(5678, 1234, installedBingLan, [weixinExe])
        == LiveTrayArtworkPreference.DefaultSnapshot
        && TrayArtworkMatchRules.ResolveLiveArtworkPreference(0, 1234, installedBingLan, [installedBingLan, weixinExe])
        == LiveTrayArtworkPreference.DefaultSnapshot,
        "其他第三方应用或混合候选不得绕过系统托盘快照");
}

static void TestTaskbarFullHide()
{
    foreach (var topBar in new[] { false, true })
    foreach (var dock in new[] { false, true })
    {
        Assert((TaskbarFullHideRules.UnavailableReason(true, topBar, dock) is null) == (topBar || dock),
            $"完全隐藏至少需要一个托盘入口，顶栏={topBar}，Dock={dock}");
        Assert(TaskbarFullHideRules.UnavailableReason(false, topBar, dock) is not null,
            "不支持托盘的环境不能通过 Dock 绕过限制");
    }
    Assert(TaskbarFullHideRules.ShouldDeferTrayClose(true, true, false)
        && TaskbarFullHideRules.ShouldDeferTrayClose(true, false, true),
        "关闭最后一个入口或正在退出完全隐藏时先恢复原生任务栏");
    Assert(!TaskbarFullHideRules.ShouldDeferTrayClose(true, true, true)
        && !TaskbarFullHideRules.ShouldDeferTrayClose(false, true, false),
        "另一个入口接管完全隐藏或恢复完成后可关闭");

    foreach (var (name, process) in new[]
    {
        ("Windows.UI.Core.CoreWindow", "StartMenuExperienceHost"),
        ("Windows.UI.Core.CoreWindow", "SEARCHHOST"),
        ("ControlCenterWindow", "shellhost"),
        ("NotificationCenterWindow", "ShellHost"),
        ("NotificationCenterWindow", "ShellExperienceHost"),
        ("TopLevelWindowForOverflowXamlIsland", "Explorer"),
        ("NotifyIconOverflowWindow", "Explorer"),
        ("LauncherTipContextMenu", "Explorer")
    })
    {
        var kind = TaskbarFullHideRules.Classify(name, process);
        Assert(TaskbarFullHideRules.Decide(kind, false, false, 0, false) == new TaskbarFullHideDecision(true, true, false),
            $"应与系统面板一起显示：{name}/{process}");
    }

    Assert(TaskbarFullHideRules.Classify("LauncherTipContextMenu", "OtherApp") == TaskbarFullHideForeground.Ordinary,
        "非 Explorer 进程的同名窗口不得当作开始右键菜单");

    var bar = TaskbarFullHideRules.Classify("Shell_SecondaryTrayWnd", "Explorer");
    Assert(TaskbarFullHideRules.Classify("Shell_TrayWnd", "EXPLORER") == TaskbarFullHideForeground.Taskbar,
        "主任务栏识别不受 Explorer 进程名大小写影响");
    Assert(TaskbarFullHideRules.Classify("NotificationCenterWindow", "OtherApp") == TaskbarFullHideForeground.Ordinary,
        "普通应用同名窗口不能触发任务栏显示");
    var app = TaskbarFullHideRules.Classify("ControlCenterWindow", "OtherApp");
    Assert(bar == TaskbarFullHideForeground.Taskbar && app == TaskbarFullHideForeground.Ordinary, "分类校验窗口类与进程");
    Assert(!TaskbarFullHideRules.Decide(bar, false, false, 0, false).Show, "任务栏独自拿前台不建立面板会话");
    var menu = TaskbarFullHideRules.Decide(TaskbarFullHideForeground.Panel, false, false, 0, false);
    const string shellWindow = "Windows.UI.Core.CoreWindow";
    foreach (var foreground in new[]
    {
        TaskbarFullHideRules.Classify("Progman", "explorer"),
        TaskbarFullHideRules.Classify("WorkerW", "explorer"),
        TaskbarFullHideRules.Classify("TopLevelWindowForOverflowXamlIsland",
            ShellSurfaceWindows.ClassifySystemMenu("TopLevelWindowForOverflowXamlIsland", "explorer", isPresented: false)),
        TaskbarFullHideRules.Classify("NotifyIconOverflowWindow",
            ShellSurfaceWindows.ClassifySystemMenu("NotifyIconOverflowWindow", "explorer", isPresented: false)),
        TaskbarFullHideRules.Classify(shellWindow,
            ShellSurfaceWindows.ClassifySystemMenu(shellWindow, "ShellExperienceHost", "新通知")),
        TaskbarFullHideRules.Classify(shellWindow,
            ShellSurfaceWindows.ClassifySystemMenu(shellWindow, "ShellHost", isPresented: false))
    })
    {
        Assert(!TaskbarFullHideRules.Decide(foreground, false, false, 0, false).Show
            && TaskbarFullHideRules.Decide(foreground, menu.PanelSession, false, 0, false)
                == new TaskbarFullHideDecision(false, false, true),
            "桌面、已隐藏的托盘浮窗或普通通知持有前台时，任务栏应保持隐藏或结束已打开的面板会话");
    }
    Assert(TaskbarFullHideRules.Decide(app, false, true, 0, false).Show, "冰蓝调用期间临时显示");
    Assert(TaskbarFullHideRules.IsStillHidden(false, false, false, false)
        && !TaskbarFullHideRules.IsStillHidden(null, false, false, false)
        && !TaskbarFullHideRules.IsStillHidden(true, false, false, false)
        && !TaskbarFullHideRules.IsStillHidden(false, true, false, false)
        && !TaskbarFullHideRules.IsStillHidden(false, false, true, false)
        && !TaskbarFullHideRules.IsStillHidden(false, false, false, true),
        "后台检查未返回时只保留同一组已确认隐藏、仍不可见且输入关闭的任务栏");
    Assert(TaskbarFullHideRules.Decide(bar, true, false, 599, false).Show
        && TaskbarFullHideRules.Decide(bar, true, false, 600, true).Show
        && TaskbarFullHideRules.Decide(bar, true, false, 600, false).SessionEnded
        && TaskbarFullHideRules.Decide(app, true, false, 0, false).SessionEnded,
        "会话内等待焦点过渡及任务栏上的指针，离开后收回");
    var xamlPopup = TaskbarFullHideRules.Classify("Xaml_WindowedPopupClass", "Explorer");
    Assert(TaskbarFullHideRules.Decide(bar, true, false, 2000, false, taskbarMenuOpen: true)
            == new TaskbarFullHideDecision(true, true, false)
        && TaskbarFullHideRules.Decide(xamlPopup, false, false, 0, false, taskbarMenuOpen: true)
            == new TaskbarFullHideDecision(true, true, false)
        && TaskbarFullHideRules.Decide(app, true, false, 0, false, taskbarMenuOpen: true).SessionEnded,
        "开始右键等任务栏菜单打开期间不得因鼠标移入菜单而超时收起，切到普通应用仍应收回");
    Assert(!TaskbarFullHideRules.ShouldReleaseFocus(false, false, null, true)
        && TaskbarFullHideRules.ShouldReleaseFocus(true, false, null, false)
        && TaskbarFullHideRules.ShouldReleaseFocus(false, false, TaskbarPassiveFocusRules.MinimizeGraceWindowMs, false)
        && !TaskbarFullHideRules.ShouldReleaseFocus(false, false, TaskbarPassiveFocusRules.MinimizeGraceWindowMs + 1, false)
        && !TaskbarFullHideRules.ShouldReleaseFocus(false, false, 300, true)
        && TaskbarFullHideRules.ShouldReleaseFocus(false, true, null, false)
        && !TaskbarFullHideRules.ShouldReleaseFocus(false, true, null, true),
        "启动、最小化边界和面板结束可交还焦点，Win 键过渡不抢焦点");
    Assert(!TaskbarFullHideRules.CanChangeVisibility(true, false)
        && !TaskbarFullHideRules.CanChangeVisibility(false, true)
        && TaskbarFullHideRules.CanChangeVisibility(true, true)
        && TaskbarFullHideRules.CanChangeVisibility(false, false), "显隐前必须确认对应输入状态");
    Assert(TaskbarFullHideRules.ShouldKeepTaskbarHiddenForQuickLink(quickLinkActive: true, explicitReveal: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForQuickLink(quickLinkActive: false, explicitReveal: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForQuickLink(quickLinkActive: true, explicitReveal: true, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForQuickLink(quickLinkActive: true, explicitReveal: false, otherPanelForeground: true),
        "Win+X 快捷菜单期间应保持任务栏隐藏，仅在显式临时显示或其他系统面板接管时让出");
    Assert(TaskbarFullHideRules.ShouldKeepTaskbarHiddenForSilentInput(silentInputActive: true, explicitReveal: false, panelSession: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForSilentInput(silentInputActive: false, explicitReveal: false, panelSession: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForSilentInput(silentInputActive: true, explicitReveal: true, panelSession: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForSilentInput(silentInputActive: true, explicitReveal: false, panelSession: true, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForSilentInput(silentInputActive: true, explicitReveal: false, panelSession: false, otherPanelForeground: true),
        "静默点击托盘图标期间应仅启用输入并保持任务栏隐藏，显式显示或系统面板会话时让出");
    Assert(TaskbarFullHideRules.ShouldKeepTaskbarHiddenForStartMenu(startMenuActive: true, explicitReveal: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForStartMenu(startMenuActive: false, explicitReveal: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForStartMenu(startMenuActive: true, explicitReveal: true, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForStartMenu(startMenuActive: true, explicitReveal: false, otherPanelForeground: true),
        "从 Dock 打开开始菜单期间应仅启用输入并保持任务栏隐藏，显式显示或切换至其他系统面板时让出");
    Assert(TaskbarFullHideRules.ShouldKeepTaskbarHiddenForNativeTray(nativeTrayActive: true, explicitReveal: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForNativeTray(nativeTrayActive: false, explicitReveal: false, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForNativeTray(nativeTrayActive: true, explicitReveal: true, otherPanelForeground: false)
        && !TaskbarFullHideRules.ShouldKeepTaskbarHiddenForNativeTray(nativeTrayActive: true, explicitReveal: false, otherPanelForeground: true),
        "从冰蓝顶栏打开 Win11 原生托盘折叠区期间应仅启用输入并保持任务栏隐藏，显式显示或切换至其他系统面板时让出");
    Assert(TaskbarFullHideRules.ShouldRetryStartupFailure(failureCount: 1, permanentEnvironmentBlock: false, isRestoring: false)
        && TaskbarFullHideRules.ShouldRetryStartupFailure(failureCount: 2, permanentEnvironmentBlock: false, isRestoring: false)
        && !TaskbarFullHideRules.ShouldRetryStartupFailure(failureCount: TaskbarFullHideRules.MaxTransientStartupAttempts, permanentEnvironmentBlock: false, isRestoring: false)
        && !TaskbarFullHideRules.ShouldRetryStartupFailure(failureCount: 0, permanentEnvironmentBlock: false, isRestoring: false)
        && !TaskbarFullHideRules.ShouldRetryStartupFailure(failureCount: 1, permanentEnvironmentBlock: true, isRestoring: false)
        && !TaskbarFullHideRules.ShouldRetryStartupFailure(failureCount: 1, permanentEnvironmentBlock: false, isRestoring: true),
        "完全隐藏启动瞬时失败应有界重试，永久环境冲突或恢复期间不得重试");

    var journal = new TaskbarFullHideJournal(TaskbarFullHideJournal.CurrentSchemaVersion, Guid.NewGuid(),
        42, DateTime.UtcNow.Ticks, 3);
    Assert(TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(journal)) == journal, "恢复记录保留原始 AppBar 位");
    var cached = journal with { Shell = new TaskbarFullHideShell(43, DateTime.UtcNow.Ticks, [101L, 102L]) };
    var parsed = TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(cached));
    Assert(cached.CanApplyTo(parsed) && !cached.CanApplyTo(null)
        && !cached.CanApplyTo(cached with { RunId = Guid.NewGuid() })
        && !cached.CanApplyTo(cached with { Shell = cached.Shell with { ExplorerPid = 44 } })
        && !cached.CanApplyTo(cached with { Shell = cached.Shell with { ExplorerStartedUtcTicks = cached.Shell.ExplorerStartedUtcTicks + 1 } })
        && !cached.CanApplyTo(cached with { Shell = cached.Shell with { TaskbarHandles = [101L, 103L] } }),
        "后台任务栏写入须匹配当前恢复记录、Explorer 进程及整组任务栏窗口");
    Assert(parsed?.Shell is { } shell && shell.ExplorerPid == cached.Shell.ExplorerPid
        && shell.ExplorerStartedUtcTicks == cached.Shell.ExplorerStartedUtcTicks
        && shell.TaskbarHandles.SequenceEqual(cached.Shell.TaskbarHandles), "恢复保留带 Explorer 身份的任务栏句柄");
    Assert(TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(cached with
        { Shell = cached.Shell with { TaskbarHandles = [0] } })) is null, "损坏的任务栏句柄不用于恢复");
    Assert(TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(journal with { SchemaVersion = 2 })) is null
        && TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(journal with { OriginalAppBarFlags = -1 })) is null
        && TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(journal with { RunId = Guid.Empty })) is null
        && TaskbarFullHideJournal.Parse(JsonSerializer.Serialize(journal).Replace(",\"OriginalAppBarFlags\":3", "")) is null
        && TaskbarFullHideJournal.Parse("{") is null, "拒绝未知、缺失及损坏的恢复记录");
}

static void TestTaskbarFullHidePersistence()
{
    var folder = Path.Combine(Path.GetTempPath(), $"BingLan-full-hide-{Guid.NewGuid():N}");
    Directory.CreateDirectory(folder);
    try
    {
        var store = new LocalStateStore(folder);
        File.WriteAllText(store.StatePath, """
            { "SchemaVersion": 71, "Taskbar": { "Mode": 3, "EdgeRevealMode": 2, "FullHide": true } }
            """);
        var state = store.Load();
        Assert(state.SchemaVersion == AppState.CurrentSchemaVersion && !state.Taskbar.FullHide && state.Taskbar.Mode == TaskbarMode.Blur
            && state.Taskbar.EdgeRevealMode == TaskbarEdgeRevealMode.Disabled,
            "v71 升级关闭新设置并保留原模式和触边选项");
        state.Taskbar.FullHide = true;
        store.Save(state);
        state = store.Load();
        Assert(state.Taskbar.FullHide, "v72 保存和重读独立开关");
        DesktopModeRules.Apply(DesktopMode.WindowsNative, state.Dock, state.Taskbar);
        Assert(!state.Taskbar.FullHide, "Windows 原生方案关闭完全隐藏");
        DesktopModeRules.Apply(DesktopMode.AppleStyle, state.Dock, state.Taskbar);
        Assert(state.Taskbar.FullHide, "苹果式方案开启完全隐藏");
        var package = ThemeRules.Export(state, "试验", new ThemeArea(0, 0, 1920, 1080), new Version(0, 0, 0));
        Assert(!JsonSerializer.Serialize(package).Contains(nameof(TaskbarState.FullHide), StringComparison.Ordinal),
            "主题不导出完全隐藏设置");
        ThemeRules.ApplyStyle(package, state.Style, state.Taskbar);
        Assert(state.Taskbar.FullHide, "主题导入保留完全隐藏设置");
    }
    finally
    {
        Directory.Delete(folder, true);
    }
}

static void TestTaskbarCompatibility()
{
    var ready = new TaskbarEnvironment(26200, false, false, true, null, WindowsUpdateRevision: 3912);
    Assert(TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready).IsSupported, "Windows 11 应支持透明");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.SmartHide, ready).IsSupported, "Windows 11 应支持自动隐藏");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.Blur, ready).IsSupported, "Windows 11 应支持模糊");
    foreach (var (build, ubr) in new (int, int?)[] { (22000, 1), (22621, 4460), (22631, 4460), (26100, 3912), (26200, 1), (26300, 9975), (26300, null) })
    {
        var assessed = TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { WindowsBuild = build, WindowsUpdateRevision = ubr });
        Assert(assessed is { IsSupported: true, SubstituteMode: null },
            $"未在黑名单中的 Windows 11 {build}.{ubr} 应支持原生 XAML 透明");
    }
    var knownBad = new HashSet<(int Build, int? Ubr)> { (26300, 9975), (25999, null) };
    Assert(TaskbarCompatibility.Assess(TaskbarMode.Transparent,
        ready with { WindowsBuild = 26300, WindowsUpdateRevision = 9975 }, knownBad)
        is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
        "命中已知坏版本黑名单的 Build+UBR 应保持系统默认");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.Transparent,
        ready with { WindowsBuild = 25999, WindowsUpdateRevision = 1 }, knownBad)
        is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
        "命中已知坏版本整 Build 黑名单应保持系统默认");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsXamlKeyTripped = true })
        is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
        "已触发 XAML 熔断的指纹应保持系统默认");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsExplorerPidExhausted = true })
        is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
        "该 Explorer 已加载过组件且无法重连时应保持系统默认");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.SmartHide, ready with { WindowsBuild = 26300, WindowsUpdateRevision = 9975 }, knownBad).SubstituteMode is null
        && TaskbarCompatibility.Assess(TaskbarMode.SystemDefault, ready with { WindowsBuild = 26300, WindowsUpdateRevision = 9975 }, knownBad).SubstituteMode is null,
        "原生任务栏的其他模式不需要 XAML 会话");
    foreach (var mode in new[] { TaskbarMode.Transparent, TaskbarMode.Blur })
    {
        foreach (var build in new[] { 22000, 22621, 26100, 26300 })
        {
            var environment = ready with { WindowsBuild = build };
            Assert(TaskbarCompatibility.Assess(mode, environment) is { IsSupported: true, SubstituteMode: null },
                $"Windows 11 {build} 应通过 XAML 支持 {mode}");
            Assert(TaskbarCompatibility.Assess(mode, environment with { IsXamlKeyTripped = true })
                is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
                $"Windows 11 {build} 的 {mode} 触发 XAML 熔断时应保持系统默认");
            Assert(TaskbarCompatibility.Assess(mode, environment with { IsExplorerPidExhausted = true })
                is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
                $"Windows 11 {build} 的 {mode} 无法重连组件时应保持系统默认");
        }
        Assert(TaskbarCompatibility.Assess(mode,
            ready with { WindowsBuild = 26300, WindowsUpdateRevision = 9975 }, knownBad)
            is { IsSupported: true, SubstituteMode: TaskbarMode.SystemDefault },
            $"{mode} 命中 XAML 黑名单时应保持系统默认");
        Assert(TaskbarCompatibility.Assess(mode,
            ready with { WindowsBuild = 19045, IsXamlKeyTripped = true, IsExplorerPidExhausted = true }, knownBad)
            is { IsSupported: true, SubstituteMode: null },
            $"Windows 10 {mode} 不依赖 XAML 会话");
    }
    foreach (var mode in new[] { TaskbarMode.Transparent, TaskbarMode.Blur, TaskbarMode.SmartHide })
    {
        var windows10 = TaskbarCompatibility.Assess(mode, ready with { WindowsBuild = 19045 });
        Assert(windows10 is { IsSupported: true, SubstituteMode: null }, $"Windows 10 应支持 {mode}");
        Assert(!TaskbarCompatibility.Assess(mode, ready with { WindowsBuild = 19045, CompetingCustomizer = "TaskbarX" })
            .IsSupported, $"Windows 10 上其他任务栏工具运行时 {mode} 应让出");
    }
    Assert(!TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { WindowsBuild = 19045, IsRemoteSession = true })
        .IsSupported, "Windows 10 远程桌面中不应透明");
    Assert(!TaskbarCompatibility.Assess(TaskbarMode.Blur, ready with { WindowsBuild = 19045, IsHighContrast = true })
        .IsSupported, "Windows 10 对比度主题下不应模糊");
    Assert(!TaskbarCompatibility.Assess(TaskbarMode.Blur, ready with { WindowsBuild = 26100, IsRemoteSession = true })
        .IsSupported, "远程桌面中透明替换前仍先拒绝");
    Assert(!TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { WindowsBuild = 26100, IsHighContrast = true, IsXamlKeyTripped = true })
        .IsSupported, "对比度主题下应优先保持系统默认");
    Assert(TaskbarCompatibility.UsesWin32Taskbar(19045) && !TaskbarCompatibility.UsesWin32Taskbar(22000),
        "Build 22000 起为 XAML 任务栏");
    Assert(TaskbarCompatibility.Assess(TaskbarMode.SmartHide, ready with { WindowsBuild = 30000 }).IsSupported,
        "透明适配的限制不应阻断系统自动隐藏");
    Assert(
        TaskbarCompatibility.Assess(TaskbarMode.Blur, ready with { IsSystemTransparencyEnabled = false }).IsSupported,
        "系统透明效果关闭时模糊由适配层自行开启，不再拒绝");
    Assert(
        TaskbarCompatibility.Assess(TaskbarMode.SystemDefault, ready with { WindowsBuild = 19045 }).IsSupported,
        "系统默认在任何环境都可用");
    Assert(
        !TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsHighContrast = true }).IsSupported,
        "对比度主题下不应透明");
    Assert(
        TaskbarCompatibility.Assess(TaskbarMode.SmartHide, ready with { IsHighContrast = true }).IsSupported,
        "对比度主题不影响自动隐藏");
    Assert(
        !TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsRemoteSession = true }).IsSupported,
        "远程桌面中不应透明");
    Assert(
        TaskbarCompatibility.Assess(TaskbarMode.Transparent, ready with { IsSystemTransparencyEnabled = false }).IsSupported,
        "系统透明效果关闭时透明由适配层自行开启，不再拒绝");
    var competing = TaskbarCompatibility.Assess(
        TaskbarMode.SmartHide,
        ready with { CompetingCustomizer = "TranslucentTB" });
    Assert(!competing.IsSupported && competing.Reason.Contains("TranslucentTB"), "其他任务栏工具运行时应让出");
}

static void TestTaskbarRecovery()
{
    var transparent = new TaskbarCheckpoint { TransparencyApplied = true };
    var parsed = TaskbarCheckpoint.Parse(transparent.Serialize());
    Assert(parsed is { TransparencyApplied: true, AutoHideApplied: false }, "检查点应往返保存");
    Assert(TaskbarCheckpoint.Parse("""{"SchemaVersion":1,"TransparencyApplied":true}""")
        is { TransparencyApplied: true, XamlSessionName: null }, "旧窗口材质检查点仍可恢复");
    var xaml = new TaskbarCheckpoint { XamlSessionName = @"Local\BingLan.Taskbar.Xaml.0123456789abcdef0123456789abcdef" };
    Assert(TaskbarCheckpoint.Parse(xaml.Serialize())?.XamlSessionName == xaml.XamlSessionName,
        "XAML 恢复记录保留会话身份");
    Assert(!TaskbarRecovery.Plan(xaml, currentAutoHide: false).ResetTransparency,
        "XAML 透明不应重置没有改过的旧窗口材质");
    Assert(TaskbarCheckpoint.Parse("{not json") is null, "损坏的检查点应被忽略");
    Assert(TaskbarCheckpoint.Parse("""{"SchemaVersion": 99}""") is null, "未来版本的检查点应被忽略");

    var plan = TaskbarRecovery.Plan(transparent, currentAutoHide: false);
    Assert(plan.ResetTransparency && plan.SetAutoHide is null, "透明检查点只恢复外观");

    var ownedTransparency = new TaskbarCheckpoint
    {
        TransparencyApplied = true,
        OriginalSystemTransparency = false
    };
    var ownedRoundTrip = TaskbarCheckpoint.Parse(ownedTransparency.Serialize());
    Assert(ownedRoundTrip?.OriginalSystemTransparency == false, "自行开启的透明效果应记录原值");
    Assert(
        TaskbarRecovery.Plan(ownedRoundTrip!, currentAutoHide: false) is { ResetSystemTransparency: true },
        "由本程序开启的系统透明效果应被关回");
    Assert(
        TaskbarRecovery.Plan(transparent, currentAutoHide: false) is { ResetSystemTransparency: false },
        "本来就开启的系统透明效果不应被改动");

    var win10Accent = new TaskbarCheckpoint { TransparencyApplied = true };
    var win10Plan = TaskbarRecovery.Plan(TaskbarCheckpoint.Parse(win10Accent.Serialize())!, currentAutoHide: false);
    Assert(win10Plan is { ResetTransparency: true, SetAutoHide: null, ResetSystemTransparency: false },
        "Windows 10 透明（窗口材质）检查点应只把材质恢复为禁用，不动系统透明效果与自动隐藏");

    var autoHide = new TaskbarCheckpoint { AutoHideApplied = true, OriginalAutoHide = false };
    Assert(
        TaskbarRecovery.Plan(autoHide, currentAutoHide: true).SetAutoHide == false,
        "由本程序开启的自动隐藏应被关闭");
    Assert(
        TaskbarRecovery.Plan(autoHide, currentAutoHide: false).SetAutoHide is null,
        "用户已自行关闭自动隐藏时不应再改动");
    Assert(
        TaskbarRecovery.Plan(autoHide, currentAutoHide: false, storedAutoHide: true).SetAutoHide == false,
        "任务栏已显示但 Windows 仍记着自动隐藏时，应关闭并保留检查点直到清除");
    Assert(
        TaskbarRecovery.Plan(
            new TaskbarCheckpoint { AutoHideApplied = true, OriginalAutoHide = true },
            currentAutoHide: false, storedAutoHide: true).SetAutoHide is null,
        "原本就开着自动隐藏时，残留标记不应被关闭");
    Assert(
        TaskbarRecovery.Plan(new TaskbarCheckpoint(), currentAutoHide: true)
            is { ResetTransparency: false, SetAutoHide: null, ResetSystemTransparency: false },
        "空检查点不应改动任务栏");
}

static void TestTaskbarBreaker()
{
    var breaker = new TaskbarFailureBreaker(3);
    Assert(!breaker.RecordFailure() && !breaker.RecordFailure(), "前两次失败不应熔断");
    breaker.RecordSuccess();
    Assert(breaker.ConsecutiveFailures == 0, "成功后应清零");
    breaker.RecordFailure();
    breaker.RecordFailure();
    Assert(breaker.RecordFailure() && breaker.IsTripped, "连续三次失败应熔断");
}

static void TestOnboardingFlagMigration()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-onboarding-{Guid.NewGuid():N}");
    try
    {
        var fresh = new LocalStateStore(temp).Load();
        Assert(!fresh.OnboardingCompleted, "新安装应显示首次引导");

        var store = new LocalStateStore(temp);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 14 }""");
        var upgraded = store.Load();
        Assert(upgraded.OnboardingCompleted && upgraded.SchemaVersion == AppState.CurrentSchemaVersion,
            "升级用户不应再看到首次引导");

        upgraded.OnboardingCompleted = false;
        store.Save(upgraded);
        Assert(!store.Load().OnboardingCompleted, "当前版本的引导状态应按原值保存");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestBackupRestore()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-restore-{Guid.NewGuid():N}");
    try
    {
        var store = new LocalStateStore(temp);
        var state = store.Load();
        state.TodoWidgets[0].Title = "备份时的标题";
        var first = store.CreateBackup(state);
        var second = store.CreateBackup(state);
        Assert(first != second, "同一秒内的两次备份不应互相覆盖");
        File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddMinutes(-5));
        var listed = store.ListBackups();
        Assert(listed.Count == 2 && listed[0] == second, "备份列表应按时间倒序");

        state.TodoWidgets[0].Title = "恢复前的标题";
        store.Save(state);
        var confirmation = store.ScheduleRestore(first);
        Assert(File.Exists(store.PendingRestorePath), "恢复应先排队，等待下次启动");
        Assert(store.Load(confirmation).TodoWidgets[0].Title == "备份时的标题", "确认重启后应使用备份内容");
        Assert(!File.Exists(store.PendingRestorePath), "恢复完成后应删除排队文件");
        Assert(
            store.ListBackups().Any(path => Path.GetFileName(path).StartsWith("widgets-before-restore-", StringComparison.Ordinal)),
            "恢复前应另存当前状态");

        var invalid = Path.Combine(temp, "invalid.json");
        File.WriteAllText(invalid, "{ not json");
        var rejected = false;
        try
        {
            store.ScheduleRestore(invalid);
        }
        catch (JsonException)
        {
            rejected = true;
        }
        Assert(rejected && !File.Exists(store.PendingRestorePath), "损坏的备份应被拒绝且不排队");

        File.WriteAllText(store.PendingRestorePath, "{ not json");
        Assert(store.Load().TodoWidgets[0].Title == "备份时的标题", "损坏的排队文件应被忽略");
        Assert(!File.Exists(store.PendingRestorePath), "损坏的排队文件应被清除");
    }
    finally
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, true);
        }
    }
}

static void TestDesktopModes()
{
    var dock = new DockState { VisibilityMode = DockVisibilityMode.SmartHide };
    var taskbar = new TaskbarState();
    Assert(DesktopModeRules.Detect(dock, taskbar) == DesktopMode.WindowsNative, "默认应为 Windows 原生");

    dock.PinnedApps.Add(new DockPinnedApp { DisplayName = "编辑器", ExecutablePath = @"C:\Apps\Editor.exe" });
    DesktopModeRules.Apply(DesktopMode.IceBlueHybrid, dock, taskbar);
    Assert(dock.IsEnabled && taskbar.Mode == TaskbarMode.Transparent, "冰蓝混合应开启 Dock 并透明任务栏");
    Assert(dock.VisibilityMode == DockVisibilityMode.ReserveWorkArea, "模式应写入 Dock 的安全默认显示方式");
    Assert(dock.PinnedApps.Count == 1, "切换模式不应改变固定应用");
    Assert(DesktopModeRules.Detect(dock, taskbar) == DesktopMode.IceBlueHybrid, "应识别冰蓝混合");

    DesktopModeRules.Apply(DesktopMode.AppleStyle, dock, taskbar);
    Assert(taskbar.Mode == TaskbarMode.SmartHide && dock.IsEnabled, "苹果式应让任务栏自动隐藏");
    Assert(taskbar.FullHide, "苹果式应一并开启完全隐藏任务栏");
    Assert(DesktopModeRules.Match(dock, new TaskbarState { Mode = TaskbarMode.SmartHide }, null)
            is { Mode: DesktopMode.AppleStyle, TaskbarChanged: false },
        "完全隐藏出现之前保存的苹果式设置不应被标为自定义");
    foreach (var other in new[] { DesktopMode.IceBlueHybrid, DesktopMode.WindowsNative })
    {
        var otherDock = new DockState();
        var otherTaskbar = new TaskbarState { FullHide = true };
        DesktopModeRules.Apply(other, otherDock, otherTaskbar);
        Assert(!otherTaskbar.FullHide, $"{other} 方案应关闭完全隐藏");
        otherTaskbar.FullHide = true;
        Assert(DesktopModeRules.Match(otherDock, otherTaskbar, null) is { TaskbarChanged: true },
            $"{other} 方案下开启完全隐藏应显示为自定义");
    }

    taskbar.Mode = TaskbarMode.Blur;
    Assert(DesktopModeRules.Detect(dock, taskbar) == DesktopMode.IceBlueHybrid, "Dock 加模糊任务栏也属于冰蓝混合");

    taskbar.Mode = TaskbarMode.SystemDefault;
    Assert(DesktopModeRules.Detect(dock, taskbar) is null, "单独调整后应识别为自定义组合");

    DesktopModeRules.Apply(DesktopMode.WindowsNative, dock, taskbar);
    Assert(!dock.IsEnabled && taskbar.Mode == TaskbarMode.SystemDefault, "Windows 原生应关闭 Dock 并恢复任务栏");
}

static void TestTaskbarPersistence()
{
    var temp = Path.Combine(Path.GetTempPath(), $"BingLan-taskbar-{Guid.NewGuid():N}");
    Directory.CreateDirectory(temp);
    try
    {
        var store = new LocalStateStore(temp);
        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 13, "Dock": { "IsEnabled": true } }""");
        var migrated = store.Load();
        Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "v13 状态应迁移到当前版本");
        Assert(migrated.Taskbar.Mode == TaskbarMode.SystemDefault, "迁移后任务栏应保持系统默认");
        Assert(migrated.Dock.IsEnabled, "迁移不应改变 Dock 设置");

        migrated.Taskbar.Mode = TaskbarMode.SmartHide;
        store.Save(migrated);
        Assert(store.Load().Taskbar.Mode == TaskbarMode.SmartHide, "任务栏模式应保存");

        File.WriteAllText(store.StatePath, """{ "SchemaVersion": 14, "Taskbar": { "Mode": 42 } }""");
        Assert(store.Load().Taskbar.Mode == TaskbarMode.SystemDefault, "未知模式应回到系统默认");
    }
    finally
    {
        Directory.Delete(temp, true);
    }
}

static void TestThemeExportExcludesPersonalInfo()
{
    var state = LocalStateStore.CreateDefault();
    state.InformationWidgets[0].GreetingName = "张小明";
    state.InformationWidgets[0].WeatherCity = "杭州市";
    TodoService.Add(state.TodoWidgets[0], "私密待办内容");

    var note = NoteService.CreateDefaultWidget();
    NoteService.CommitContent(note, "私密便签");
    state.NoteWidgets.Add(note);

    state.FileBoxes[0].Items.Add(
        new FileMappingState { Path = @"C:\Users\someone\Desktop\secret.docx" });

    state.Dock.PinnedApps.Add(new DockPinnedApp
    {
        DisplayName = "工具",
        ExecutablePath = @"C:\Users\someone\AppData\Local\Apps\Tool.exe"
    });
    state.Dock.PinnedApps.Add(new DockPinnedApp
    {
        DisplayName = "记事本",
        AppUserModelId = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"
    });

    var package = ThemeRules.Export(
        state, "测试主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 1, 0));

    using var stream = new MemoryStream();
    ThemeArchive.Write(stream, package);
    stream.Position = 0;

    using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
    var decodedValues = new List<string>();
    foreach (var entry in archive.Entries)
    {
        using var entryStream = entry.Open();
        using var document = JsonDocument.Parse(entryStream);
        decodedValues.AddRange(CollectJsonStrings(document.RootElement));
    }
    var decodedText = string.Join("\n", decodedValues);

    string[] forbidden =
        ["张小明", "杭州市", "私密待办内容", "私密便签", "secret.docx", @"C:\Users", "someone"];
    foreach (var value in forbidden)
    {
        Assert(!decodedText.Contains(value, StringComparison.Ordinal), $"主题导出不应包含：{value}");
    }
    Assert(decodedText.Contains("Tool.exe", StringComparison.Ordinal), "主题导出应保留可执行文件名");
    Assert(
        decodedText.Contains("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", StringComparison.Ordinal),
        "主题导出应保留应用用户模型 ID");
}

static IEnumerable<string> CollectJsonStrings(JsonElement element)
{
    switch (element.ValueKind)
    {
        case JsonValueKind.Object:
            foreach (var property in element.EnumerateObject())
            {
                yield return property.Name;
                foreach (var value in CollectJsonStrings(property.Value))
                {
                    yield return value;
                }
            }
            break;
        case JsonValueKind.Array:
            foreach (var item in element.EnumerateArray())
            {
                foreach (var value in CollectJsonStrings(item))
                {
                    yield return value;
                }
            }
            break;
        case JsonValueKind.String:
            yield return element.GetString() ?? string.Empty;
            break;
    }
}

static void TestThemePackageRoundTripAndRelativeLayout()
{
    var exportState = LocalStateStore.CreateDefault();
    var timeDate = exportState.DesktopExperience.GetComponent(DesktopComponentKind.TimeDate);
    timeDate.Placement = new WindowPlacement { Left = 192, Top = 104, Width = 384, Height = 208 };
    timeDate.IsVisible = false;
    timeDate.Appearance.BackgroundColor = "#123456";

    var package = ThemeRules.Export(
        exportState, "测试主题", new ThemeArea(0, 0, 1920, 1040), new Version(0, 1, 0));

    using var stream = new MemoryStream();
    ThemeArchive.Write(stream, package);
    stream.Position = 0;

    var result = ThemeArchive.Read(stream, new Version(0, 1, 0));
    Assert(result.Succeeded, $"主题包读取应成功：{result.Error}");

    var experience = DesktopExperienceRules.CreateDefault();
    ThemeRules.ApplyVisuals(result.Package!, experience, new ThemeArea(100, 50, 3840, 2080));

    var restoredTimeDate = experience.GetComponent(DesktopComponentKind.TimeDate);
    Assert(NearlyEqual(restoredTimeDate.Placement.Left, 484), "TimeDate 左边距未按比例还原");
    Assert(NearlyEqual(restoredTimeDate.Placement.Top, 258), "TimeDate 上边距未按比例还原");
    Assert(NearlyEqual(restoredTimeDate.Placement.Width, 768), "TimeDate 宽度未按比例还原");
    Assert(NearlyEqual(restoredTimeDate.Placement.Height, 416), "TimeDate 高度未按比例还原");
    Assert(!restoredTimeDate.IsVisible, "组件可见性未随主题包往返保留");
    Assert(restoredTimeDate.Appearance.BackgroundColor == "#123456", "组件外观颜色未随主题包往返保留");
}

static bool NearlyEqual(double a, double b) => Math.Abs(a - b) < 0.01;

static void TestThemePackageRejectsUnsafeContent()
{
    var appVersion = new Version(0, 1, 0);
    var validManifest = BuildManifestJson(ThemeManifest.FormatName, 1, "0.1.0");

    using (var traversal = BuildZip(("../evil.json", "{}")))
    {
        var result = ThemeArchive.Read(traversal, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "路径穿越条目应被拒绝");
    }

    using (var scriptEntry = BuildZip(("manifest.json", validManifest), ("run.ps1", "Write-Host evil")))
    {
        var result = ThemeArchive.Read(scriptEntry, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "脚本文件条目应被拒绝");
    }

    using (var badFormat = BuildZip(("manifest.json", BuildManifestJson("other", 1, "0.1.0"))))
    {
        var result = ThemeArchive.Read(badFormat, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "非冰蓝主题格式应被拒绝");
    }

    using (var futureSchema = BuildZip(
        ("manifest.json", BuildManifestJson(ThemeManifest.FormatName, 99, "0.1.0"))))
    {
        var result = ThemeArchive.Read(futureSchema, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "未来版本的主题包应被拒绝");
    }

    using (var tooNewApp = BuildZip(
        ("manifest.json", BuildManifestJson(ThemeManifest.FormatName, 1, "9.0.0"))))
    {
        var result = ThemeArchive.Read(tooNewApp, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "要求更高应用版本的主题包应被拒绝");
    }

    using (var oversizedTokens = BuildZip(
        ("manifest.json", validManifest),
        ("tokens.json", new string('a', (int)ThemeArchive.MaximumEntryBytes + 1))))
    {
        var result = ThemeArchive.Read(oversizedTokens, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "超大条目应被拒绝");
    }

    using (var notAZip = new MemoryStream(Encoding.UTF8.GetBytes("not a zip file")))
    {
        var result = ThemeArchive.Read(notAZip, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "非法压缩包应被拒绝");
    }

    using (var manifestOnly = BuildZip(("manifest.json", validManifest)))
    {
        var result = ThemeArchive.Read(manifestOnly, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "缺少外观和布局的主题包应被拒绝");
    }

    using (var badVersion = BuildZip(
        ("manifest.json", BuildManifestJson(ThemeManifest.FormatName, 1, "not-a-version")),
        ("tokens.json", "{}"),
        ("layout.json", "{}")))
    {
        var result = ThemeArchive.Read(badVersion, appVersion);
        Assert(!result.Succeeded && result.Error.Length > 0, "无效的最低版本号应被拒绝");
    }

    var pathLike = new ThemePackage();
    pathLike.Bindings.Apps.Add(new ThemeAppBinding { Slot = "browser", DisplayName = @"C:\Users\someone\app" });
    ThemeRules.Normalize(pathLike);
    Assert(pathLike.Bindings.Apps.Single().DisplayName.Length == 0, "像路径的应用显示名不应进入主题包");
}

static string BuildManifestJson(string format, int schemaVersion, string minimumAppVersion) =>
    "{" +
    $"\"Format\":\"{format}\"," +
    $"\"SchemaVersion\":{schemaVersion}," +
    "\"Name\":\"测试主题\"," +
    $"\"MinimumAppVersion\":\"{minimumAppVersion}\"" +
    "}";

static MemoryStream BuildZip(params (string Name, string Content)[] entries)
{
    var stream = new MemoryStream();
    using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var entryStream = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(content);
            entryStream.Write(bytes, 0, bytes.Length);
        }
    }
    stream.Position = 0;
    return stream;
}

static void TestThemeValueNormalization()
{
    var package = new ThemePackage();
    package.Tokens.Components.Add(new ThemeComponentTokens
    {
        Kind = DesktopComponentKind.TimeDate,
        FontScale = 100,
        CornerRadius = -5,
        Appearance = new WidgetAppearanceState { BackgroundOpacity = 5 }
    });
    package.Layout.Components.Add(new ThemeComponentPlacement
    {
        Kind = DesktopComponentKind.TimeDate,
        X = -1,
        Y = 2,
        Width = 5,
        Height = 0
    });
    package.Bindings.Apps.Add(new ThemeAppBinding { ExecutableName = @"C:\evil\x.exe" });
    package.Bindings.Apps.Add(new ThemeAppBinding { ExecutableName = "app.exe", AppUserModelId = @"a\b" });

    ThemeRules.Normalize(package);

    var tokens = package.Tokens.Components.Single();
    Assert(
        tokens.FontScale is >= DesktopExperienceRules.MinimumFontScale and <= DesktopExperienceRules.MaximumFontScale,
        "字号缩放未钳制到合法范围");
    Assert(
        tokens.CornerRadius is >= WidgetAppearanceRules.MinimumCornerRadius and <= WidgetAppearanceRules.MaximumCornerRadius,
        "圆角未钳制到合法范围");
    Assert(
        tokens.Appearance.BackgroundOpacity is >= WidgetAppearanceRules.MinimumBackgroundOpacity and <= 1d,
        "主体透明度未钳制到合法范围");

    var placement = package.Layout.Components.Single();
    Assert(placement.X is >= 0d and <= 1d, "布局 X 未钳制到 0..1");
    Assert(placement.Y is >= 0d and <= 1d, "布局 Y 未钳制到 0..1");
    Assert(placement.Width is > 0d and <= 1d, "布局宽度未钳制到 0..1");
    Assert(placement.Height is > 0d and <= 1d, "布局高度未钳制到 0..1");
    Assert(placement.X + placement.Width <= 1d + 1e-9, "布局 X+宽度超出工作区");
    Assert(placement.Y + placement.Height <= 1d + 1e-9, "布局 Y+高度超出工作区");

    var pathLikeBinding = package.Bindings.Apps[0];
    var normalBinding = package.Bindings.Apps[1];
    Assert(pathLikeBinding.ExecutableName is null, "路径式可执行文件名应被丢弃");
    Assert(normalBinding.ExecutableName == "app.exe", "合法可执行文件名应保留");
    Assert(normalBinding.AppUserModelId is null, "包含反斜杠的应用模型 ID 应被丢弃");
}

static void TestThemeSlotBindingResolution()
{
    var bindings = new ThemeBindings
    {
        Apps =
        [
            new ThemeAppBinding { Slot = "browser", ExecutableName = "chrome.exe" },
            new ThemeAppBinding { Slot = "chat", ExecutableName = "QQ.exe" }
        ]
    };

    var result = ThemeRules.ResolveBindings(bindings, (_, executableName) =>
        executableName == "msedge.exe"
            ? new DockPinnedApp
            {
                DisplayName = "Edge",
                ExecutablePath = @"C:\Program Files\Microsoft\Edge\msedge.exe"
            }
            : null);

    Assert(result.Resolved.Count == 1, "应只解析出一个可用应用");
    Assert(
        result.Resolved[0].ExecutablePath!.EndsWith("msedge.exe", StringComparison.OrdinalIgnoreCase),
        "解析出的应用应为 msedge");
    Assert(
        result.Missing.Count == 1 && result.Missing[0].Slot == "chat",
        "未匹配的聊天槽位应记为缺失");

    Assert(AppSlotCatalog.SlotFor("CHROME.EXE") == "browser", "浏览器可执行文件槽位识别错误");
    Assert(AppSlotCatalog.SlotFor("unknown.exe") == "other", "未知可执行文件应归为其他槽位");
}

static void TestDesktopSurfaceRegression()
{
    // 当受控集合仅统计可见且未最小化窗口时，已提升且全部在桌面表面之上不应重复触发 Raise。
    Assert(
        DesktopSurfaceRules.ActionFor(cardsRaised: true, desktopShown: true, anySurfaceCovered: false)
            == DesktopSurfaceAction.None,
        "所有可见卡片均在桌面表面之上时不应重复触发提升");
    Assert(
        DesktopSurfaceRules.ActionFor(cardsRaised: true, desktopShown: true, anySurfaceCovered: true)
            == DesktopSurfaceAction.Raise,
        "任一可见卡片被桌面表面遮挡时应再次触发提升");
    Assert(
        DesktopSurfaceRules.ActionFor(cardsRaised: false, desktopShown: true, anySurfaceCovered: false)
            == DesktopSurfaceAction.Raise,
        "首次进入显示桌面时，即使当前无可见受控卡片也应完成状态切换");
    Assert(
        DesktopSurfaceRules.ActionFor(cardsRaised: true, desktopShown: false, anySurfaceCovered: false)
            == DesktopSurfaceAction.Lower,
        "退出显示桌面时已提升卡片必须回落");

    // 显示桌面期间任务栏/置顶外壳与免激活工具窗不阻断提升，普通窗口立即阻断。
    Assert(
        !DesktopSurfaceRules.IsDesktopShown(desktopSurfaceFound: true, ordinaryWindowsAboveSurface: 0, hasActiveApplication: true),
        "有活动普通应用前台时不应判定为显示桌面");
    Assert(
        DesktopSurfaceRules.IsDesktopShown(desktopSurfaceFound: true, ordinaryWindowsAboveSurface: 0, hasActiveApplication: false),
        "桌面表面存在且无普通窗口和活动应用时应判定为显示桌面");
    Assert(
        !DesktopSurfaceRules.CountsAsOrdinaryWindow(shellProcess: true, "Shell_TrayWnd"),
        "任务栏窗口不应被归类为阻断显示桌面的普通窗口");
    Assert(
        DesktopSurfaceRules.CountsAsOrdinaryWindow(shellProcess: true, "CabinetWClass"),
        "文件资源管理器窗口应被归类为普通窗口");
}

static void TestEmptyTodoAndHiddenQuickLaunchDoNotResurrect()
{
    var temp = Directory.CreateTempSubdirectory("BingLanIssue21Regression-");
    try
    {
        var store = new LocalStateStore(temp.FullName);

        // 场景 1：用户清空所有待办并隐藏快捷入口（即使开启了清爽桌面），保存后重新加载不应复活。
        var state = LocalStateStore.CreateDefault();
        state.CleanDesktopEnabled = true;
        state.TodoWidgets.Clear();
        state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible = false;
        state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible = false;
        store.Save(state);

        var reloaded = store.Load();
        Assert(reloaded.TodoWidgets.Count == 0, "清空待办重启加载后不应凭空新增待办");
        Assert(!reloaded.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible,
            "隐藏待办重启加载后可见性应保持关闭");
        Assert(!reloaded.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible,
            "开启清爽桌面且隐藏快捷入口后，重启加载不应复活快捷入口");
        Assert(reloaded.CleanDesktopEnabled, "清爽桌面开关状态应原样保留");

        // 场景 2：从旧版 Schema（如 v48）迁移时，空待办与隐藏快捷入口也不得被迁移逻辑重置为显示。
        var legacyJson = $$"""
            {
              "SchemaVersion": 48,
              "CleanDesktopEnabled": true,
              "TodoWidgets": [],
              "DesktopExperience": {
                "Components": [
                  { "Kind": {{(int)DesktopComponentKind.Todo}}, "IsVisible": false },
                  { "Kind": {{(int)DesktopComponentKind.QuickLaunch}}, "IsVisible": false }
                ]
              }
            }
            """;
        File.WriteAllText(store.StatePath, legacyJson);
        if (File.Exists(store.StatePath + ".bak"))
        {
            File.Delete(store.StatePath + ".bak");
        }

        var migrated = store.Load();
        Assert(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "旧版状态应迁移到当前 SchemaVersion");
        Assert(migrated.TodoWidgets.Count == 0, "旧版空待办迁移后不应注入默认待办");
        Assert(!migrated.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible,
            "旧版隐藏待办迁移后不应被改回显示");
        Assert(!migrated.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible,
            "旧版清爽桌面下隐藏的快捷入口迁移后不应被改回显示");

        // 场景 3：DesktopExperienceRules.Normalize 不得改写用户关闭的 Todo 与 QuickLaunch 可见性。
        DesktopExperienceRules.Normalize(migrated.DesktopExperience);
        Assert(!migrated.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible
            && !migrated.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible,
            "规范化桌面组件状态时不应复活已关闭的待办或快捷入口");
    }
    finally
    {
        temp.Delete(recursive: true);
    }
}

static void TestTodoViewPlacementRules()
{
    var work = new CardRect(0, 32, 1920, 1008);

    // 贴右侧的待办切到更宽的周历：右边缘保持不动、向左展开；再切回列表回到原坐标。
    var rightList = new CardRect(1580, 100, 300, 336);
    var (weekLeft, weekTop) = TodoViewPlacementRules.ComputeToggledPosition(rightList, 520, 460, work);
    Assert(Math.Abs(weekLeft + 520 - rightList.Right) < 0.01 && Math.Abs(weekTop - 100) < 0.01,
        "右侧待办展开周历应保持右沿贴齐并向左展开");
    var (backLeft, backTop) = TodoViewPlacementRules.ComputeToggledPosition(
        new CardRect(weekLeft, weekTop, 520, 460), 300, 336, work, (rightList.Left, rightList.Top));
    Assert(Math.Abs(backLeft - rightList.Left) < 0.01 && Math.Abs(backTop - rightList.Top) < 0.01,
        "未拖动时切回列表应精准回到展开前的右侧原位");

    // 即使没有 savedAnchor（如重启后在周历切回列表），右侧半区卡片仍应保持右沿对齐而非留在偏左位置。
    var (noAnchorLeft, _) = TodoViewPlacementRules.ComputeToggledPosition(
        new CardRect(weekLeft, weekTop, 520, 460), 300, 336, work);
    Assert(Math.Abs(noAnchorLeft - rightList.Left) < 0.01,
        "右侧半区周历切回列表即使无暂存锚点也应保持右沿对齐");

    // 贴右下角的待办：同时保持右沿与底沿，切回列表回到原位。
    var bottomRight = new CardRect(1600, 680, 300, 340);
    var (brWeekLeft, brWeekTop) = TodoViewPlacementRules.ComputeToggledPosition(bottomRight, 520, 460, work);
    Assert(Math.Abs(brWeekLeft + 520 - bottomRight.Right) < 0.01
        && Math.Abs(brWeekTop + 460 - bottomRight.Bottom) < 0.01,
        "右下角待办展开周历应同时向左、向上展开并贴齐右下沿");

    // 贴左侧的待办：保持左沿不动、向右展开。
    var leftList = new CardRect(40, 100, 300, 336);
    var (lWeekLeft, lWeekTop) = TodoViewPlacementRules.ComputeToggledPosition(leftList, 520, 460, work);
    Assert(Math.Abs(lWeekLeft - 40) < 0.01 && Math.Abs(lWeekTop - 100) < 0.01,
        "左侧待办展开周历应保持左沿不动并向右展开");
}

static void TestTeardownIsolation()
{
    var executed = new List<string>();
    var loggedErrors = new List<string>();
    var failureCount = TeardownIsolation.RunAll(
        [
            ("Step1", () => executed.Add("Step1")),
            ("TaskbarFullHide", () =>
            {
                executed.Add("TaskbarFullHide");
                throw new InvalidOperationException("simulated full-hide dispose failure");
            }),
            ("TaskbarAdapter", () => executed.Add("TaskbarAdapter")),
            ("Shutdown", () => executed.Add("Shutdown"))
        ],
        (step, _) => loggedErrors.Add(step));

    Assert(failureCount == 1, $"应统计到 1 步失败，实际 {failureCount}");
    Assert(executed.SequenceEqual(["Step1", "TaskbarFullHide", "TaskbarAdapter", "Shutdown"]),
        $"单步异常不应阻断后续任务栏恢复与退出步骤，实际执行：{string.Join(",", executed)}");
    Assert(loggedErrors.SequenceEqual(["TaskbarFullHide"]),
        $"应精确记录失败步骤名，实际：{string.Join(",", loggedErrors)}");

    var oomPropagated = false;
    try
    {
        TeardownIsolation.RunStep("Oom", () => throw new OutOfMemoryException("oom"));
    }
    catch (OutOfMemoryException)
    {
        oomPropagated = true;
    }
    Assert(oomPropagated, "OutOfMemoryException 不得被收尾隔离吞掉");
}

static void TestTrayAttentionOrphanMatching()
{
    Assert(TrayAttentionMatchRules.MatchesAttentionLabel("微信", "微信"), "完全相等应匹配");
    Assert(TrayAttentionMatchRules.MatchesAttentionLabel("微信 - 2 条新消息", "微信"), "短横分隔状态应匹配");
    Assert(TrayAttentionMatchRules.MatchesAttentionLabel("企业微信: 方波", "企业微信"), "冒号分隔账号应匹配");
    Assert(!TrayAttentionMatchRules.MatchesAttentionLabel("微信输入法", "微信"), "词边界保护：微信不得误匹配微信输入法");
    Assert(!TrayAttentionMatchRules.MatchesAttentionLabel("微信开发者工具", "微信"), "词边界保护：微信不得误匹配微信开发者工具");

    // 双开微信：账号 1 有 PID，账号 2 为 GUID-only 孤儿图标；相邻还有微信输入法与企业微信。
    var candidates = new TrayAttentionCandidate[]
    {
        new(0, 1001, @"C:\Weixin\Weixin.exe", "微信"),
        new(1, 0, null, "微信 - 新消息"),
        new(2, 0, null, "微信输入法"),
        new(3, 0, null, "企业微信: 方波")
    };
    var orphanHints = new TrayAttentionOrphanHint[]
    {
        new(new HashSet<uint> { 1001 }, ["微信", "Weixin"]),
        new(new HashSet<uint> { 2002 }, ["微信", "Weixin"]),
        new(new HashSet<uint> { 3003 }, ["企业微信", "WXWork"])
    };
    var highlighted = TrayAttentionMatchRules.FindHighlightedIndices(
        candidates,
        new HashSet<uint> { 1001, 2002, 3003 },
        orphanHints: orphanHints);
    Assert(highlighted.SetEquals([0, 1, 3]),
        $"双开微信与企业微信应唯一点亮且不误亮微信输入法，实际：{string.Join(",", highlighted)}");

    // 歧义保护：存在两个未绑定“微信”孤儿图标时，宁漏不错。
    var ambiguousCandidates = new TrayAttentionCandidate[]
    {
        new(0, 0, null, "微信"),
        new(1, 0, null, "微信: 账号2")
    };
    var ambiguousHighlighted = TrayAttentionMatchRules.FindHighlightedIndices(
        ambiguousCandidates,
        new HashSet<uint> { 2002 },
        orphanHints: [new TrayAttentionOrphanHint(new HashSet<uint> { 2002 }, ["微信"])]);
    Assert(ambiguousHighlighted.Count == 0, "多于一个未绑定同名孤儿图标时不得模糊点亮");
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

namespace BingLan.Core.Models;

/// <summary>
/// Pure tab routing rules for the flat, fold-free settings center.
/// Maps deep-link sections and individual control names to their owning horizontal tab key
/// so settings search and deep links always switch directly to the right tab.
/// </summary>
public static class SettingsTabRules
{
    // AppearancePage tabs
    public const string AppearanceGlobalTab = "Appearance:Global";
    public const string AppearanceLayoutTab = "Appearance:Layout";

    // GeneralPage tabs
    public const string GeneralCommonTab = "General:Common";
    public const string GeneralHotkeysTab = "General:Hotkeys";
    public const string GeneralBackupTab = "General:Backup";

    // Dock subpage tabs
    public const string DockBasicTab = "Dock:Basic";
    public const string DockAppsTab = "Dock:Apps";
    public const string DockAdvancedTab = "Dock:Advanced";

    // TopBar subpage tabs
    public const string TopBarBasicTab = "TopBar:Basic";
    public const string TopBarModulesTab = "TopBar:Modules";
    public const string TopBarAdvancedTab = "TopBar:Advanced";

    // Taskbar subpage tabs
    public const string TaskbarModeTab = "Taskbar:Mode";
    public const string TaskbarHideTab = "Taskbar:Hide";

    // Launcher subpage tabs
    public const string LauncherBasicTab = "Launcher:Basic";
    public const string LauncherContentTab = "Launcher:Content";

    // Built-in component detail tabs
    public const string ComponentContentTab = "Component:Content";
    public const string ComponentLookTab = "Component:Look";

    // Widget (FileBox / Note) detail tabs
    public const string WidgetBasicTab = "Widget:Basic";
    public const string WidgetAutoTab = "Widget:Auto";
    public const string WidgetLookTab = "Widget:Look";

    private static readonly Dictionary<string, string> ControlToTab = new(StringComparer.Ordinal)
    {
        // Appearance -> Layout & Themes
        ["ApplyLayoutButton"] = AppearanceLayoutTab,
        ["PresetPreviewImage"] = AppearanceLayoutTab,
        ["QuietInformationPresetRadio"] = AppearanceLayoutTab,
        ["GlacierWorkbenchPresetRadio"] = AppearanceLayoutTab,
        ["TransparentApplePresetRadio"] = AppearanceLayoutTab,
        ["CenterClockPresetRadio"] = AppearanceLayoutTab,
        ["RainmeterImportStatusText"] = AppearanceLayoutTab,
        ["ThemeStatusText"] = AppearanceLayoutTab,

        // General -> Hotkeys
        ["HotkeysSettingsGroup"] = GeneralHotkeysTab,
        ["GeneralLauncherHotkeyRow"] = GeneralHotkeysTab,
        ["ToggleGameModeHotkeyButton"] = GeneralHotkeysTab,
        ["LauncherFilesHotkeyButton"] = GeneralHotkeysTab,
        ["LauncherGroupsHotkeyButton"] = GeneralHotkeysTab,
        ["PeekBoxesHotkeyButton"] = GeneralHotkeysTab,
        ["ToggleWidgetsHotkeyButton"] = GeneralHotkeysTab,
        ["QuickTodoHotkeyButton"] = GeneralHotkeysTab,
        ["ToggleDesktopIconsHotkeyButton"] = GeneralHotkeysTab,

        // General -> Backup & Diagnostics
        ["BackupList"] = GeneralBackupTab,
        ["DataDirectoryText"] = GeneralBackupTab,
        ["CopyDiagnosticSummaryButton"] = GeneralBackupTab,
        ["ExportDiagnosticBundleButton"] = GeneralBackupTab,
        ["EmailDiagnosticFeedbackButton"] = GeneralBackupTab,
        ["DiagnosticRecordingCheckBox"] = GeneralBackupTab,

        // Dock -> Apps
        ["DockPinnedList"] = DockAppsTab,
        ["DockHiddenList"] = DockAppsTab,

        // Dock -> Advanced & Appearance
        ["DockMaximizeReleaseRow"] = DockAdvancedTab,
        ["DockMaximizeReleaseCheckBox"] = DockAdvancedTab,
        ["DockBackgroundMaximizeRow"] = DockAdvancedTab,
        ["DockRevealModeRow"] = DockAdvancedTab,
        ["DockRevealModeComboBox"] = DockAdvancedTab,
        ["DockBounceOnAttentionRow"] = DockAdvancedTab,
        ["DockStartMenuButtonCheckBox"] = DockAdvancedTab,
        ["DockLauncherButtonCheckBox"] = DockAdvancedTab,
        ["DockShowDesktopButtonCheckBox"] = DockAdvancedTab,
        ["DockTaskViewButtonCheckBox"] = DockAdvancedTab,
        ["DockRecentWindowsButtonCheckBox"] = DockAdvancedTab,
        ["DockQuickSettingsButtonCheckBox"] = DockAdvancedTab,
        ["DockControlCenterButtonRow"] = DockAdvancedTab,
        ["DockControlCenterButtonCheckBox"] = DockAdvancedTab,
        ["DockMusicWidgetRow"] = DockAdvancedTab,
        ["DockMusicWidgetCheckBox"] = DockAdvancedTab,
        ["DockClockDisplayRow"] = DockAdvancedTab,
        ["DockClockDisplayComboBox"] = DockAdvancedTab,
        ["DockClockSecondsRow"] = DockAdvancedTab,
        ["DockClockSecondsCheckBox"] = DockAdvancedTab,
        ["DockWeatherWidgetRow"] = DockAdvancedTab,
        ["DockWeatherWidgetCheckBox"] = DockAdvancedTab,
        ["DockCpuWidgetRow"] = DockAdvancedTab,
        ["DockCpuWidgetCheckBox"] = DockAdvancedTab,
        ["DockNetSpeedWidgetRow"] = DockAdvancedTab,
        ["DockNetSpeedWidgetCheckBox"] = DockAdvancedTab,
        ["DockAutoIconSizeCheckBox"] = DockAdvancedTab,
        ["DockHoverMagnificationScaleRow"] = DockAdvancedTab,
        ["DockHoverMagnificationScaleSlider"] = DockAdvancedTab,
        ["DockInnerPaddingSlider"] = DockAdvancedTab,
        ["DockBottomGapSlider"] = DockAdvancedTab,
        ["DockFlushWithMaximizedWindowsCheckBox"] = DockAdvancedTab,
        ["MotionSelector"] = DockAdvancedTab,
        ["DockAutoHideAlwaysRow"] = DockAdvancedTab,
        ["DockRevealOnAttentionRow"] = DockAdvancedTab,
        ["DockAllowElevatedWindowControlRow"] = DockAdvancedTab,
        ["AppearanceDockPartRow"] = DockAdvancedTab,
        ["DockFollowLookRadio"] = DockAdvancedTab,
        ["DockCustomLookRadio"] = DockAdvancedTab,
        ["DockCustomLookPanel"] = DockAdvancedTab,
        ["DockColorEditor"] = DockAdvancedTab,
        ["DockOpacitySlider"] = DockAdvancedTab,
        ["DockFrostedRow"] = DockAdvancedTab,

        // TopBar -> Modules
        ["TopBarAppMenuRow"] = TopBarModulesTab,
        ["TopBarAppMenuButtonCheckBox"] = TopBarModulesTab,
        ["TopBarAppMenuPositionRow"] = TopBarModulesTab,
        ["TopBarAppMenuPositionComboBox"] = TopBarModulesTab,
        ["TopBarVisualEditorPanel"] = TopBarModulesTab,
        ["TopBarSearchBehaviorGroup"] = TopBarModulesTab,
        ["TopBarSearchInlineCheckBox"] = TopBarModulesTab,
        ["TopBarResetOrderButton"] = TopBarModulesTab,

        // TopBar -> Advanced & Appearance
        ["TopBarHeightSlider"] = TopBarAdvancedTab,
        ["AppearanceTopBarPartRow"] = TopBarAdvancedTab,
        ["TopBarFollowLookRadio"] = TopBarAdvancedTab,
        ["TopBarCustomLookRadio"] = TopBarAdvancedTab,
        ["TopBarCustomLookPanel"] = TopBarAdvancedTab,
        ["TopBarColorEditor"] = TopBarAdvancedTab,
        ["TopBarOpacitySlider"] = TopBarAdvancedTab,
        ["TopBarInkRow"] = TopBarAdvancedTab,
        ["TopBarAutoInkRadio"] = TopBarAdvancedTab,
        ["TopBarWhiteInkRadio"] = TopBarAdvancedTab,
        ["TopBarDarkInkRadio"] = TopBarAdvancedTab,

        // Taskbar -> Hide
        ["TaskbarFullHideCheck"] = TaskbarHideTab,
        ["TaskbarPopupPanel"] = TaskbarHideTab,
        ["TaskbarEdgeRevealComboBox"] = TaskbarHideTab,
        ["QuietTaskbarFlashCheckBox"] = TaskbarHideTab,

        // Launcher -> Content & Appearance
        ["LauncherRecentFilesRow"] = LauncherContentTab,
        ["LauncherEverythingRow"] = LauncherContentTab,
        ["LauncherEverythingCheckBox"] = LauncherContentTab,
        ["LauncherAutoFrequentRow"] = LauncherContentTab,
        ["LauncherHideSystemToolsRow"] = LauncherContentTab,
        ["LauncherHiddenAppsRow"] = LauncherContentTab,
        ["LauncherFavoriteModeRow"] = LauncherContentTab,
        ["LauncherFavoriteModeComboBox"] = LauncherContentTab,
        ["AppearanceLauncherPartRow"] = LauncherContentTab,
        ["LauncherFollowLookRadio"] = LauncherContentTab,
        ["LauncherCustomLookRadio"] = LauncherContentTab,
        ["LauncherCustomLookPanel"] = LauncherContentTab,
        ["LauncherColorEditor"] = LauncherContentTab,
        ["LauncherOpacitySlider"] = LauncherContentTab,
        ["LauncherCornerRadiusSlider"] = LauncherContentTab,

        // Component -> Look
        ["ComponentFollowSharedLookRow"] = ComponentLookTab,
        ["ComponentFollowSharedLookButton"] = ComponentLookTab,
        ["ComponentLookLightRadio"] = ComponentLookTab,
        ["ComponentLookDarkRadio"] = ComponentLookTab,
        ["ComponentLookClearRadio"] = ComponentLookTab,
        ["SelectedComponentFontRow"] = ComponentLookTab,
        ["SelectedComponentFontPicker"] = ComponentLookTab,
        ["SelectedComponentFontScaleSlider"] = ComponentLookTab,
        ["SelectedComponentTextColorEditor"] = ComponentLookTab,
        ["SelectedComponentBackgroundColorEditor"] = ComponentLookTab,
        ["SelectedComponentHeaderRows"] = ComponentLookTab,
        ["SelectedComponentHeaderColorEditor"] = ComponentLookTab,
        ["SelectedComponentHeaderOpacitySlider"] = ComponentLookTab,
        ["SelectedComponentOpacitySlider"] = ComponentLookTab,
        ["SelectedComponentCornerRadiusSlider"] = ComponentLookTab,
        ["SelectedComponentDensityRow"] = ComponentLookTab,
        ["SelectedComponentDensitySelector"] = ComponentLookTab,
        ["SelectedComponentWidthEditor"] = ComponentLookTab,
        ["SelectedComponentHeightEditor"] = ComponentLookTab,

        // Widget -> Auto & Behavior
        ["FileBoxCollectPanel"] = WidgetAutoTab,
        ["FileBoxCollectTypes"] = WidgetAutoTab,
        ["FileBoxExtraExtensionsEditor"] = WidgetAutoTab,
        ["FileBoxDesktopHintPanel"] = WidgetAutoTab,
        ["FileBoxAutomationCheckBox"] = WidgetAutoTab,
        ["FileBoxDeleteOriginalsCheckBox"] = WidgetAutoTab,
        ["FileBoxHideWhenIdleRow"] = WidgetAutoTab,
        ["FileBoxGroupTabsRow"] = WidgetAutoTab,
        ["FileBoxMergeIntoRow"] = WidgetAutoTab,

        // Widget -> Look
        ["SelectedWidgetFollowSharedLookRow"] = WidgetLookTab,
        ["SelectedWidgetFollowSharedLookButton"] = WidgetLookTab,
        ["SelectedWidgetAppearanceHost"] = WidgetLookTab
    };

    public static string? ResolveTabForSection(string? section) => section switch
    {
        "Layout" or "Theme" => AppearanceLayoutTab,
        "Hotkeys" => GeneralHotkeysTab,
        "Backup" or "Privacy" or "Diagnostics" or "Feedback" => GeneralBackupTab,
        _ => null
    };

    public static bool TryGetTabForSetting(string? controlName, out string tabKey)
    {
        if (!string.IsNullOrWhiteSpace(controlName) && ControlToTab.TryGetValue(controlName, out var found))
        {
            tabKey = found;
            return true;
        }

        tabKey = string.Empty;
        return false;
    }

    public static IReadOnlyDictionary<string, string> RegisteredControlMappings => ControlToTab;
}

<div align="center">

<img src="docs/images/icon.png" width="76" height="76" alt="冰蓝桌面图标">

# 冰蓝桌面

**乱桌面，一键变整洁好看。** Windows 11 桌面整理与美化，个人使用免费。

[官方网站与演示](https://binglan.win) · [下载 v1.5.0](https://github.com/keros68/binglan/releases/tag/v1.5.0) · [使用说明](docs/USER-GUIDE.md) · [开发说明](docs/DEVELOPMENT.md) · [English](README_en.md)

</div>

<p align="center">
  <img src="docs/images/before-after.webp" width="860" alt="同一个桌面整理前后：满屏图标归进收纳盒，时间、天气、性能、频谱和 Dock 排列整齐">
</p>

- **一键换桌面**：在“桌面方案”应用“作者同款”，桌面文件和程序归进收纳盒，卡片、顶栏和 Dock 一次排好。
- **不动原文件**：收纳盒只记录路径。应用前自动备份，可随时撤销。
- **退出即恢复**：无需管理员权限，退出后任务栏和桌面图标恢复原状。

国内直连下载与演示见 **[binglan.win](https://binglan.win)**。画面为软件实际界面，文件为示例。

## 功能

- **桌面卡片**：时钟（可显示秒和农历）、天气（彩色昼夜图标）、CPU / 内存 / 网速、音频频谱；时间、天气、性能卡可改成小、标准、大三档格子并选样式；可选外设电量卡片与[计时卡片](docs/USER-GUIDE.md#计时卡片)（倒计时、番茄钟、按天或跨天累计的循环提醒），默认关闭。卡片停留在桌面层，`Win+D` 后仍可见。
- **待办与便签**：今日列表与 1–5 周农历周历，支持截止提醒、关联文件和未完成跨天保留，可复制周报或按日期范围导出。
- **文件收纳盒**：按类型归类桌面文件和程序，文档可按 Word、Excel、PPT、TXT、PDF 等分别收纳。盒子可折叠、贴边隐藏，多个盒子可合成分区或标签页，图片显示缩略图；也可直接显示某个文件夹的内容并随文件夹变化更新；右键可换程序打开文件；可隐藏原生桌面图标。只记录路径，不移动原文件。
- **Dock 与总览卡**　可固定应用和文件夹、查看运行状态与窗口缩略图，支持智能隐藏。微信、QQ、TIM、飞书、企业微信和钉钉收进托盘后，点击 Dock 可恢复窗口。多账号时优先打开有提醒的账号，其次是最近使用的账号，无法确定时可手动选择。需要多开时，右键应用图标选择「启动新实例」。控制中心和小组件默认关闭。控制中心位置可选，支持 WLAN、蓝牙、实时音量、亮度、定时关机和托盘图标。小组件可显示音乐、天气、日期与时间、CPU 和网速。日期可单独显示，也可搭配时间，点击打开月历。Dock 时钟可单独开启「显示秒」。总览卡（`Ctrl+Alt+F`）汇总应用分类、常用文件夹和本机搜索，可选择将图标板常驻桌面。直接打开分组时，可用的本地入口会先显示，其余项目在扫描完成后补齐。
- **顶部信息条与任务栏**　顶栏显示音量、电量、网络、输入法、外设电量和可选的正在播放。在「模块编排」中拖动「冰蓝菜单」可换边或排序，点击「×」可隐藏，点击「未启用模块」中的「冰蓝菜单」可恢复。任务栏可设为透明、模糊、智能隐藏或完全隐藏。可让顶栏在显示桌面图标时收起，期间暂停完全隐藏，保留 Windows 托盘入口。Windows 11 x64 上，顶栏、Dock 和控制中心共用冰蓝托盘面板，打开或刷新时自动合并显示常显和折叠的应用图标。
- **外观与设置**　可选浅色玻璃、深色玻璃和纯透明材质，卡片背景可选磨砂或半透明。“晴雪”布局把时间、天气、性能和待办在右侧排成一列，“作者同款”可一键换成演示视频里的桌面并随时撤销。冰蓝分别记住笔记本屏、外接屏、多屏组合和 Windows 远程桌面的卡片位置与大小。临时更改分辨率或缩放后，切回原来的设置即可恢复原位。多屏时还可为每块显示器单独布局，让 Dock 只显示本屏窗口。主题导出时去除个人信息，设置支持搜索（`Ctrl+F`）。

各项设置的详细用法见 [使用说明](docs/USER-GUIDE.md)。

<p align="center">
  <img src="docs/images/desktop.jpg" alt="冰蓝桌面 1.0 实拍：顶部信息条、折叠的收纳盒与待办、时钟、性能与天气卡片、外设电量条和冰蓝 Dock">
</p>

<p align="center">
  <img src="docs/images/settings.png" width="760" alt="冰蓝桌面设置中心：桌面方案页">
</p>

<p align="center">
  <img src="docs/images/materials.png" width="840" alt="冰蓝桌面三种内置材质对比：浅色玻璃、深色玻璃和纯透明推荐效果">
</p>

在「冰蓝 Dock → 尺寸与高级」可开启「最近窗口按钮」，点击后预览并切换最多六个窗口。窗口顺序只在本次运行中保留。

满宽顶栏智能隐藏时，会为重叠窗口的最小化、最大化和关闭按钮留出位置。全屏游戏或视频默认自动开启免打扰，退出全屏后恢复。可在「通用设置」关闭自动开启，或为窗口化游戏手动开启免打扰。

## 下载与快速开始

- **推荐**：打开官网 **[binglan.win](https://binglan.win)** 获取加速直连下载（含安装版、免安装版与夸克网盘）。
- **GitHub Releases**：[v1.5.0 发布页](https://github.com/keros68/binglan/releases/tag/v1.5.0) · [安装版](https://github.com/keros68/binglan/releases/download/v1.5.0/BingLan-Setup-1.5.0.exe) · [免安装版](https://github.com/keros68/binglan/releases/download/v1.5.0/BingLan-1.5.0-portable.zip) · [小安装包](https://github.com/keros68/binglan/releases/download/v1.5.0/BingLan-OnlineSetup-1.5.0.exe) · `SHA256SUMS.txt`

1. **安装或解压**：安装版按当前用户安装，无需管理员权限；免安装版解压后运行 `BingLan.exe`。两者均自带 .NET 运行时，尚未加入代码签名，首次运行需按 Windows 提示放行。从 1.2.0 起另有小安装包 `BingLan-OnlineSetup-x.y.z.exe`（约 6 MB，不含 .NET 运行时）：电脑缺少 .NET 10 桌面运行库时会从微软下载，并请求一次管理员权限安装。
2. **首次设置**：按引导选择桌面方案、卡片材质和天气城市。首次引导保留 Windows 中已有的开机启动选择。没有权限修改时仍可完成引导。可从托盘图标或卡片右键菜单打开设置，在「通用设置 → 常规」重试或重新运行引导。
3. **更新与卸载**：安装版支持应用内更新，可在设置「通用设置 → 常规」或开始菜单卸载；免安装版从发布页下载新版 ZIP，退出冰蓝桌面后解压覆盖原目录，删除目录即可卸载。配置保存在 `%LOCALAPPDATA%\BingLanWidgets`。
4. **备份与恢复**　退出时如果保存失败，可以重试、另存备份或取消退出。要恢复另存的文件，请将它复制到数据目录下的 `Backups` 文件夹，在「通用设置 → 备份与诊断」选择备份。上次恢复中断时，可在这里重试恢复或保留当前设置。

系统要求：推荐 Windows 11 x64。Windows 10 版本 2004 及以上可以安装，但未经完整测试，部分功能可能异常，不再专门适配。

## 隐私与边界

- **本地存储**：无遥测；待办、便签、计时记录、文件路径、应用列表与窗口标题只保存在 `%LOCALAPPDATA%\BingLanWidgets`。
- **手动选城**：不使用 IP 或设备定位，天气城市由用户手动搜索选择（[城市数据来源与许可](docs/CITY-DATA.md#在线搜索数据)）。
- **原文件**：收纳盒的添加、排序与移除只改映射。文件夹被替换时，请核对收纳盒中的原映射，必要时移除后重新添加。重命名原文件（F2）是单独的菜单操作；删除原文件默认关闭，每次都要确认。
- **可选检查更新**：每天检查一次版本号（优先 `dl.binglan.win`，不可用时回退 GitHub），可在通用设置关闭。

## 从源码构建

依赖 .NET 10 SDK 与 PowerShell 7。打包另需 Inno Setup 6 或 7 和 Visual Studio 2022 C++ 生成工具。

```powershell
dotnet build .\BingLan.slnx -c Release
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.5.0
```

架构说明与测试命令见 [开发说明](docs/DEVELOPMENT.md)，打包选项见 [安装包说明](docs/INSTALLER.md)。

## 许可证

采用 [PolyForm Noncommercial 1.0.0](LICENSE) 许可证，Copyright © 2026 keros68。允许个人学习、研究及其他非商业用途免费使用，商业使用需另行获得书面授权。随包分发的字体与第三方声明见 [NOTICE](NOTICE.md)。

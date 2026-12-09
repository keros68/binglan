<div align="center">

<img src="docs/images/icon.png" width="76" height="76" alt="冰蓝桌面图标">

# 冰蓝桌面

**在一个轻量应用里管理 Windows 11 桌面信息、待办、文件收纳、Dock 与任务栏。**

[官方网站与演示](https://binglan.win) · [下载 v0.9.14](https://github.com/keros68/binglan/releases/tag/v0.9.14) · [使用说明](docs/USER-GUIDE.md) · [开发说明](docs/DEVELOPMENT.md) · [English](README_en.md)

</div>

<p align="center">
  <img src="docs/images/desktop.jpg" alt="冰蓝桌面实拍：顶部信息条、文件收纳盒与待办、时钟天气、实时音频频谱、快捷入口与冰蓝 Dock">
</p>

冰蓝桌面基于 .NET 10 与 WPF，用单一进程和一个设置中心替代分散的桌面小组件、文件整理、Dock 和任务栏美化工具。核心功能无需管理员权限，退出后恢复任务栏和桌面图标原状。完整演示与国内直连下载见 **[binglan.win](https://binglan.win)**。

## 核心模块

- **桌面信息与可选卡片**：时间日期（含农历与 4 套排版预设）、问候语、天气（独立卡片随框体宽高自适应缩放）、CPU / RAM / 网络、实时音频频谱（可调不透明度、按屏遮挡暂停），以及默认关闭的独立外设电量卡片（随框体自适应缩放）与计时卡片（倒计时、番茄钟与循环提醒，提示音与短时置顶均默认关闭且在全屏与系统勿扰期间抑制），作为独立卡片常驻桌面层，不遮挡其他窗口，`Win+D` 后仍可见。
- **待办周历与便签**：待办在今日列表与 1–5 周农历日历之间切换，支持截止提醒、关联文件、未完成跨天保留（默认开启）、右键复制本周/上周周报及按时间段导出（复制到剪贴板或保存为 Markdown / 文本文件）；便签支持多行文本与折叠摘要。
- **文件收纳盒与清爽桌面**：按类型映射归类文件与程序，支持紧凑标题、自动收起、悬停展开、多标签合并、贴边隐藏、平时全透明与全局快捷键浮起；可一键隐藏原生桌面图标并保留未归类区域。默认只记路径，不移动或删除原文件。
- **冰蓝 Dock 与总览卡**：支持固定应用、运行状态、未读提醒、实时窗口缩略图预览、悬停放大、智能隐藏与拖放打开，固定的文件夹点击即可展开浏览内容；总览卡整合应用分类、常用文件夹与本机搜索（可选 Everything），默认快捷键 `Ctrl+Alt+F`，支持隐藏单个应用或系统工具（可在总览卡或设置中心恢复，仅存本机且不进主题包）；总览卡与文件收纳盒的图标大小可调（小/标准/大）；文件收纳盒里的图片直接显示缩略图，悬停可放大预览。
- **顶部信息条、托盘与任务栏**：可放置屏幕顶部或底部（可选显示桌面图标时自动隐藏），集成音量、电量（含定时关机）、可选电源按钮（睡眠/确认重启与关机）、网络、输入法、外设电量（支持 Windows 原生读取、[BatteryHub](https://github.com/ekmope/BatteryHub/releases) 与只读本机 MyFinder 缓存）、可选媒体与歌词模块（本机播放状态与基础播控，默认关闭；可选本地 `.lrc` 目录或手动启用 `lrclib.net` HTTPS 在线歌词）与系统托盘浮层；任务栏支持透明、模糊、智能隐藏及完全隐藏（搭配冰蓝托盘面板自动补齐图标）：Windows 11 透明样式不再受限于固定版本白名单，改为运行时结构校验、已知异常版本排除与持久化的异常回退保护（触发后自动回退模糊，可在设置中心手动重试）；自动隐藏可检测 Windows 设置接管，并在关闭或恢复时同步清理系统持久化的隐藏状态。
- **外观、多显示器与设置中心**：内置浅色玻璃、深色玻璃、纯透明三种材质与 Rainmeter 配色字体只读导入；设置中心采用四项一级导航（桌面方案、桌面模块、外观主题、通用设置）、模块卡片网格与页内分段标签，支持每屏独立桌面配置、主题脱敏导出、全局快捷键管理与设置搜索（`Ctrl+F`）。

全部开关与详细用法见 [使用说明](docs/USER-GUIDE.md)。

<p align="center">
  <img src="docs/images/settings.png" width="760" alt="冰蓝桌面设置中心（0.9.4）：桌面方案页、快捷任务入口与左侧导航">
</p>

<p align="center">
  <img src="docs/images/materials.png" width="840" alt="冰蓝桌面三种内置材质对比：浅色玻璃、深色玻璃和纯透明推荐效果">
</p>

## 下载与快速开始

- **推荐**：打开官网 **[binglan.win](https://binglan.win)** 获取加速直连下载（含安装版、免安装版与夸克网盘）。
- **GitHub Releases**：[v0.9.14 发布页](https://github.com/keros68/binglan/releases/tag/v0.9.14) · [安装版](https://github.com/keros68/binglan/releases/download/v0.9.14/BingLan-Setup-0.9.14.exe) · [免安装版](https://github.com/keros68/binglan/releases/download/v0.9.14/BingLan-0.9.14-portable.zip) · `SHA256SUMS.txt`

1. **安装或解压**：安装版按当前用户安装，无需管理员权限；免安装版解压后运行 `BingLan.exe`。两者均自带 .NET 运行时，尚未加入代码签名，首次运行需按 Windows 提示放行。
2. **首次设置**：首次启动按四步引导选择桌面方案（默认「苹果式」）、天气城市和常用应用，完成后进入桌面；之后可从托盘图标、卡片右键或「通用设置 → 常规 → 重新运行引导」调整。
3. **更新与卸载**：安装版支持应用内更新，可在设置「通用设置 → 常规」或开始菜单卸载；免安装版从发布页下载新版 ZIP，退出冰蓝桌面后解压覆盖原目录，删除目录即可卸载。配置保存在 `%LOCALAPPDATA%\BingLanWidgets`。

系统要求：Windows 11 x64；Windows 10 版本 2004 及以上可运行（任务栏样式尚未经 Windows 10 真机验证，设置窗不显示 Mica 材质）。

## 隐私与边界

- **本地存储**：无遥测，待办、便签、计时记录、文件路径、应用列表与窗口标题仅留在 `%LOCALAPPDATA%\BingLanWidgets`；在线歌词默认关闭，启用后仅在未命中本地 `.lrc` 时向 `lrclib.net` 发送当前曲目的歌名、歌手、专辑与时长，且不写入本地歌词缓存文件。
- **手动选城**：不使用 IP 或设备定位，天气城市由用户手动搜索选择（[城市数据来源与许可](docs/CITY-DATA.md#在线搜索数据)）。
- **安全映射**：文件收纳盒的添加、排序与移除只操作路径映射，不动原文件；重命名原文件是单独的菜单操作（F2），改名后各收纳盒自动跟随；删除原文件默认关闭且每次确认。
- **可选检查更新**：每天检查一次版本号（优先 `dl.binglan.win`，不可用时回退 GitHub），可在通用设置关闭。

## 从源码构建

依赖 .NET 10 SDK 与 PowerShell 7；打包另需 Inno Setup 6 和 Visual Studio 2022 C++ 生成工具。

```powershell
dotnet build .\BingLan.slnx -c Release
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
pwsh -NoProfile -File .\installer\build.ps1 -Version 0.9.14
```

架构说明与测试命令见 [开发说明](docs/DEVELOPMENT.md)，打包选项见 [安装包说明](docs/INSTALLER.md)。

## 许可证

采用 [PolyForm Noncommercial 1.0.0](LICENSE) 许可证，Copyright © 2026 keros68。允许个人学习、研究及其他非商业用途免费使用，商业使用需另行获得书面授权。随包分发的字体与第三方声明见 [NOTICE](NOTICE.md)。

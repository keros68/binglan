# 开发说明

冰蓝桌面是基于 .NET 10 与 WPF（`net10.0-windows`）构建的 Windows 11 桌面伴侣，在一个应用宿主内统一桌面信息卡片、待办与周历、安全文件收纳盒、冰蓝总览卡、顶部信息条、冰蓝 Dock 和原生任务栏外观。面向普通用户的说明见 [使用说明](USER-GUIDE.md)。

## 仓库结构

| 路径 | 说明 |
| --- | --- |
| `src/BingLan.Core` | 核心状态模型、业务规则、主题导出/导入、持久化迁移与离线服务（无 WPF/Win32 依赖） |
| `src/BingLan.App` | WPF 界面、Win32/Shell/AppBar 适配、托盘面板、窗口协调与应用生命周期 |
| `src/BingLan.Composition` | 自有轻量 C++/WinRT 组件，调用 Windows Composition 绘制 Dock 与把手的实时毛玻璃和圆角裁剪 |
| `src/BingLan.Taskbar.Xaml` | 经验证 Windows 11 Build 上的原生任务栏背景适配 DLL（静态链接 `/MT`，支持禁用与异常恢复） |
| `tests/BingLan.SmokeTests` | 核心模型、迁移、规则与离线服务的无窗口烟雾测试 |
| `tests/BingLan.DockTests` | Dock 窗口分组、AppBar 几何、智能隐藏与交互规则测试 |
| `tests/BingLan.UiSmokeTests` | 真实 WPF 窗口、命中测试、DPI、主题与交互回归测试 |
| `tests/BingLan.InformationTests` | 桌面信息卡片、更新器与设置中心测试 |
| `tests/BingLan.NoteTests` | 普通便签与排版交互测试 |
| `installer/` | Inno Setup 安装脚本与自包含/免安装打包脚本，详见 [安装包说明](INSTALLER.md) |
| `scripts/Start-Preview.ps1` | 在 `%LOCALAPPDATA%\BingLan-Preview` 生成独立预览构建并使用隔离配置运行 |

## 技术与架构边界

- **运行环境**：由 [global.json](../global.json) 固定 .NET 10 SDK，目标框架 `net10.0-windows`；不依赖 WinForms 或 `Microsoft.Windows.SDK.NET.Ref` 托管投影。最低支持 Windows 10 2004（Build 19041），Windows 11 原生特性（Mica、Composition 毛玻璃、XAML 任务栏适配）在不支持的系统或高对比度模式下自动回退。
- **单宿主与共享服务**：桌面模块共用单一进程与托盘图标，天气、性能、窗口追踪与持久化由共享服务集中管理，避免每个窗口独立轮询；仅在启用「完全隐藏原生任务栏」时运行无界面的 `BingLan.TaskbarGuard.exe` 守护进程用于在宿主异常退出后恢复原生任务栏，以及在用户手动启用「允许 Dock 控制管理员窗口」并确认一次 UAC 后按需运行轻量原生 `BingLan.ElevatedWindowHelper.exe`（仅处理顶层窗口还原/聚焦/最小化白名单，无启动项、随主进程退出）。
- **持久化与迁移**：用户状态保存在 `%LOCALAPPDATA%\BingLanWidgets\widgets.json`，通过 `SchemaVersion` 向前迁移，使用临时文件原子替换并保留 `.bak` 与自动备份。主题导出自动剥离称呼、城市、待办、文件路径与本机偏好。
- **隐私与安全约束**：
  - 核心功能不需要管理员权限；
  - 文件收纳盒默认只记录路径，添加、排序和移除映射不修改磁盘原文件；
  - 天气城市由用户手动搜索选择（离线城市库优先，见 [城市数据来源与许可](CITY-DATA.md)），不使用 IP 或设备定位；
  - 默认无遥测，本地数据与窗口标题不上传；
  - 任务栏与桌面图标适配支持禁用、正常退出与异常崩溃恢复。

## 构建与运行

构建依赖：

- .NET 10 SDK
- PowerShell 7（`pwsh`）
- Visual Studio 2022 C++ x64 生成工具与 Windows SDK（用于编译 `BingLan.Composition`、`BingLan.Taskbar.Xaml`、`BingLan.TrayContextNative` 和 `BingLan.ElevatedWindowHelper`）
- Inno Setup 6（仅打安装包时需要）

构建整个解决方案：

```powershell
dotnet build .\BingLan.slnx -c Release
```

启动独立隔离配置的本地预览版（不影响已安装正式版数据）：

```powershell
pwsh -NoProfile -File .\scripts\Start-Preview.ps1
```

也可以直接运行并指定隔离测试模式：

```powershell
dotnet run --project .\src\BingLan.App\BingLan.App.csproj -c Release -- --interactive-qa
```

## 测试与 CI

在仓库根目录运行测试：

```powershell
# 无窗口单元测试（可在日常开发机直接运行）
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
dotnet run --project .\tests\BingLan.DockTests\BingLan.DockTests.csproj -c Release

# 以下三套测试会创建真实 WPF 窗口并模拟焦点/输入
dotnet run --project .\tests\BingLan.NoteTests\BingLan.NoteTests.csproj -c Release
dotnet run --project .\tests\BingLan.InformationTests\BingLan.InformationTests.csproj -c Release
dotnet run --project .\tests\BingLan.UiSmokeTests\BingLan.UiSmokeTests.csproj -c Release
```

定位单条 UI 测试时可设置环境变量 `BINGLAN_UI_TEST_FILTER` 按名称过滤。

GitHub Actions 工作流说明：

- `.github/workflows/ci.yml`：推送到 `main` 或发起 PR 时执行 Release 构建以及 `SmokeTests`、`DockTests`、`NoteTests`、`InformationTests`。
- `.github/workflows/ui-smoke.yml`：手动触发，在 Windows runner 上运行 `UiSmokeTests`、`InformationTests`、`NoteTests`。
- `.github/workflows/release.yml`：推送 `v*` 标签后运行全部五套测试，打包安装版、免安装版及 `SHA256SUMS.txt` 并创建草稿 Release。
- `.github/workflows/mirror-r2.yml`：GitHub 正式发布（`published` / `edited`）或手动触发时，校验 `SHA256SUMS.txt` 后同步安装包、免安装版与 `latest.json` 到 Cloudflare R2（`dl.binglan.win`），供客户端优先直连更新并在异常时回退 GitHub。

## 打包与发布

应用内更新以当前可执行文件同目录的卸载程序识别安装版。免安装版也可检查更新，从发布页下载 ZIP 后手动覆盖原目录。两种版本使用同一默认个人数据目录。

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 0.9.3
```

## 音乐播放器卡（Schema v77）

- **本地播放**：内建播放器卡（`MusicWidgetState` / `MusicService`，窗口 `MusicWidgetWindow`，引擎 `MusicPlaybackEngine`）。播放走进程内 WPF `MediaPlayer`（WMF），不另开播放器进程；支持 mp3/flac/wav/m4a/aac/wma/ogg/opus，卡面可添加文件/文件夹（递归扫描）、播放列表、播放/暂停/上一首/下一首、可拖进度条、音量与播放模式（顺序/列表循环/单曲循环/随机，纯逻辑在 `MusicService.NextIndex`）。歌词读音频同目录同名 `.lrc`（`LrcParser` 纯解析），当前行高亮滚动。播放状态经 Core 单例 `MusicPlayerService` 对外发布（快照＋事件＋控制请求），供其他卡片消费。持久化只记播放列表路径引用、当前下标、音量、播放模式、播放历史（上限 200、去重顶置）、默认音乐文件夹与歌词开关；Schema v77 幂等补卡迁移，既有数据只增不减。
- **在线音乐（可选外部组件）**：搜索/点播/歌单/排行榜经本机跟班 go-music-dl（AGPL-3.0 的独立第三方项目）取流，跟班二进制与源码都不在本仓库：构建时把官方 `music-dl.exe` 与其 `LICENSE` 放进 `src/BingLan.App/Native/companion-music\` 才随包复制（见该目录 README），缺失时 `MusicCompanionHost` 按「未部署」安静降级、音乐卡只播本地。冰蓝侧只经回环 HTTP（`127.0.0.1:18765`）与跟班通信（托管拉起/看守/退出带走、搜索页与歌单页解析、扫码登录与 Cookie 登录的账号区、内部管理员凭据 DPAPI 密封保存），跟班数据目录在 `%LocalAppData%\BingLanWidgets\music-dl-data\`、与二进制分离。在线曲目仍由本卡引擎播放；起播失败/卡住有有界看守自动换源（`MusicStartGuardRules`），历史条目按点选来源记账（单一事实源 `MusicService.AttributedEntry`＋存量回填 `RepairHistoryOrigins`）。

完整打包选项（含轻量框架依赖便携包）、安装卸载行为与第三方依赖详见 [安装包说明](INSTALLER.md) 与 [NOTICE](../NOTICE.md)。

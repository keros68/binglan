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
- **单宿主与共享服务**：桌面模块共用单一进程与托盘图标，天气、性能、窗口追踪与持久化由共享服务集中管理，避免每个窗口独立轮询；仅在启用「完全隐藏原生任务栏」时运行无界面的 `BingLan.TaskbarGuard.exe` 守护进程，用于在宿主异常退出后恢复原生任务栏。
- **持久化与迁移**：用户状态保存在 `%LOCALAPPDATA%\BingLanWidgets\widgets.json`，通过 `SchemaVersion` 向前迁移，使用临时文件原子替换并保留 `.bak` 与自动备份。主题导出自动剥离称呼、城市、待办、文件路径与本机偏好。
- **硬件点名卡**（Schema v74）：值守卡（`RollCallWidgetState` / `RollCallService`，窗口 `RollCallWidgetWindow`），卡内不存清单：安装目录 `companion` 子文件夹里的跟班程序（`硬件点名-芯.exe`，无窗口）每 90 秒扫一轮本机硬件、与同目录 `baseline.json` 比对，原子写 `点名状态.json`；冰蓝侧 `RollCallCompanionHost` 负责拉起、读状态（`RollCallStatusService` 解析，中文协议字段）、看守（状态时间戳 240 秒未更新且进程不在才重拉，连续 3 次失败停手、只在设置页标明，不弹气泡）与退出时带走跟班。卡面只显类别图标（Lucide 线条图标，`RollCallIconArt` 路径数据、描边跟随卡面字色；唯一例外是「接收器」——Lucide 无 USB 接收棒本体图，现为同款描边风格的自绘 USB 小棒图标）＋类别小字＋状态点：绿＝在、红＝缺/被换、黄＝未问到（无线配对没问到，只提醒不报警）、灰＝无基线/无数据；标题栏总灯同映射，任一类红时标题色标转红。点标题栏箭头展开明细层（缺件/被换点名——被换为「名单名 → 现机名」双名、逐件简版清单——每件一行「类别 · 显示名」短名，SN/部件号/特征码等编号参数不进卡面、只留在状态文件明细层供设置与诊断、配对设备与电量、显卡真身核对结论），文字只出现在这一层。名单外的新增件在明细里按状态文件「明细.新增」的 ident 清单标「新增」（灰点＋「（新增）」后缀，中性显示、不报警），卡面类别状态不因新增变色；计数另有「多出数」，不并入应到/实到。设置中心该卡详情含跟班状态、基线状态、「存为基线」（原子写 `点名指令.txt` 的 `save_baseline`，轮询状态文件「指令执行」确认）与「查看明细」。逐卡 `AutoHideMinutes` 走协调器同一套定时巡查（`WidgetAutoHideRules`，默认 180 分钟，每次出现重新计时，自动隐藏只藏本次会话、下次开机再出现；设置入口同为选中卡片后的“自动隐藏”下拉）。明细展开期间窗口经 `BringDetailToFront()` 临时进入置顶带（`HWND_TOPMOST`）压住相邻卡片保证文字可读，收起时先 `HWND_NOTOPMOST` 退出置顶带再 `SendToBack()` 恢复常态层级——带内提序会被桌面层级机器（表面槽位锚点的单卡抬升、协调器重排）反复压回，故不用带内提序；协调器每次重排（`RaiseCardsAboveDesktop`）与单卡抬升（`RaiseWindowForDesktopShown`）后按 `IsDetailExpanded` 重申展开卡的置顶，状态刷新同理。Schema v74 迁移：无点名卡的安装补建一张默认卡；新装默认状态同样带一张。跟班与基线不随删卡删除（删卡只删卡片状态，`companion` 文件夹保留）。跟班单实例由双保险保证：跟班进程自身抢具名互斥 `Local\BingLan.RollCallCompanion`（抢不到立即静默退出；上任崩溃遗弃的无主互斥可被接手），`RollCallCompanionHost.Launch()` 拉起前复核跟班是否已在运行、堵判死与拉起之间的时间差，`Dispose()` 杀跟班后等其死透（总预算 2 秒）再返回、免下次启动收养将死实例。注意：跟班是 PyInstaller 单文件程序，任务管理器里父子两个 OS 进程是同一实例的健康形态，实例计数一律按根进程（父进程不是跟班者）或互斥持有数，不得按进程名计数。明细层配对行的设备名由跟班在状态文件 `明细.配对[].显示名` 里算好（接收器代际名＋配对设备短名；跟班侧内置罗技 GPW 1–4 代接收器与鼠标的友好名称映射，按接收器代号 C539/C547/C54D/C543 识别代际，未收录设备显示原始名称，映射集中在一处、可扩展），冰蓝侧 `RollCallStatusService.PairedDetailText` 只拼状态尾巴、绝不拿原始 pid 代号拼名；未应答行文案为「配对：{显示名} · 无线未连接（休眠/没电/不在场）」，应答行仍用设备本名（可带电量）。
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
- Visual Studio 2022 C++ x64 生成工具与 Windows SDK（用于编译 `BingLan.Composition`、`BingLan.Taskbar.Xaml` 和 `BingLan.TrayContextNative`）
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

## 打包与发布

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 0.8.3
```

完整打包选项（含轻量框架依赖便携包）、安装卸载行为与第三方依赖详见 [安装包说明](INSTALLER.md) 与 [NOTICE](../NOTICE.md)。

# 安装包

## 云端发布

推送版本标签后由 GitHub Actions（`.github/workflows/release.yml`）在 Windows 云端机器上构建、运行全部五套测试（含会创建真实窗口的三套）、打包，并建立带四个文件（安装包、小安装包、免安装包、`SHA256SUMS.txt`）的草稿 Release：

```powershell
git tag v1.6.29
git push origin v1.6.29
```

发布前在独立的 Windows 运行器中验证全新安装、运行中卸载和任务栏恢复。测试连续三次结束候选版守护程序，前两次确认任务栏先恢复再隐藏，第三次确认任务栏保持可操作。重启冰蓝后再次核对完全隐藏。

标签构建的附件保留 30 天。重试发布作业会核对同标签草稿的附件并补齐缺失文件。补写发布说明后可运行 `gh release edit v1.6.29 --notes-file <说明文件> --draft=false` 正式发布。在 Actions 页面手动运行“发布”并填写版本号，可运行测试并生成试用包，构建附件保留 3 天。

## 应用内下载

客户端优先读取官网镜像的版本清单，失败时查询 GitHub。安装包下载总时限为 1 小时，每路连接连续 30 秒没有数据时超时。同一次下载中，连接中断后尝试从已写入的位置续传，镜像不可用时可切换到清单指定的 GitHub 地址。

分段响应须匹配请求范围和发布文件总长。服务器忽略或拒绝范围请求时改用普通下载。所有请求和跳转都限制在受信任的 HTTPS 地址内，整包大小和 SHA-256 均匹配后才可安装。取消或下载失败时清理临时文件。

## 构建

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.6.29
```

输出 `installer\bin\BingLan-Setup-1.6.29.exe` 和免安装包 `installer\bin\BingLan-1.6.29-portable.zip`。脚本先把应用发布为 win-x64 自包含程序（附带 .NET 运行时，只保留中文和英文资源），再用 Inno Setup 打包为按用户安装的安装程序，并把同一份发布输出压成免安装 zip。构建还需要 .NET 10 SDK、PowerShell 7、Visual Studio 2022 C++ x64 工具链和 Windows SDK。自有任务栏与 Dock 玻璃原生 DLL 随发布输出进入安装包。

脚本优先使用 PATH 中的 `ISCC.exe`，也会检查 Inno Setup 6 和 7 的默认安装目录。可运行 `winget install JRSoftware.InnoSetup --scope user` 安装。若缺少简体中文语言文件，从 [istrans 页面](https://jrsoftware.org/files/istrans/) 下载 `ChineseSimplified.isl` 并放入安装目录的 `Languages\` 下。

## 小安装包

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.6.29 -Online
```

输出 `installer\bin\BingLan-OnlineSetup-1.6.29.exe`，程序文件与轻量便携包相同，不含 .NET 运行时。构建时从微软 .NET 10 发布元数据取最新 Windows Desktop Runtime x64 安装程序的下载地址，下载一次并按元数据的 SHA-512 核对，再把地址与 SHA-256 编进安装程序。

- 电脑已有 .NET 10 桌面运行库时，行为与安装包相同，不需要管理员权限。
- 缺少运行库时，交互安装先说明需要下载约 55 MB 并请求管理员权限，经用户确认后从微软下载、按 SHA-256 校验，再以管理员身份运行微软的安装程序（`/install /passive /norestart`）。用户拒绝提权、下载或安装失败时停止，并建议改用完整安装包。
- 静默安装（应用内更新使用的方式）缺少运行库时直接停止，不下载也不提权。
- 文件名不以 `BingLan-Setup-` 开头：已发布版本的应用内更新按这个前缀选择安装包，小安装包不会被它们选中。

## 免安装包

ZIP 包含程序文件、`使用说明.md` 和 `字体许可`，解压后运行 `BingLan.exe` 即可。免安装版和安装版共用 `%LOCALAPPDATA%\BingLanWidgets`，同一时间只能运行一个版本。发现新版本时，在通用设置点「获取免安装版」，从发布页下载 ZIP，退出冰蓝桌面后解压覆盖原目录。

删除免安装版前先退出程序。若开启了「登录时启动」，先在设置里关闭。任务栏或桌面图标未恢复时，运行一次 `BingLan.exe --restore-taskbar`。如需彻底清理个人数据，删除 `%LOCALAPPDATA%\BingLanWidgets`。

### 轻量便携包

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.6.29 -FrameworkDependentPortable
```

生成 `installer\bin\BingLan-1.6.29-portable-framework-dependent.zip`。此构建使用 .NET 10 SDK 和原生组件的构建工具。安装 [.NET 10 Windows Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0) 后，可解压并运行 `BingLan.exe`。

## 安装程序行为

- 安装到 `%LOCALAPPDATA%\Programs\BingLan`，不需要管理员权限，不写入 `Program Files` 或 `HKLM`；要求 Windows 11 x64，Windows 10 版本 2004（Build 19041）及以上也可安装，但未经完整测试，不再专门适配。
- 在开始菜单添加“冰蓝桌面”；桌面快捷方式为可选项，默认不勾选。
- “登录 Windows 时启动冰蓝桌面”默认勾选。启动项写入受限时，安装继续，首次安装完成页提示在「通用设置 → 常规」重试。程序目录仍需当前用户有写入权限。卸载时仅删除指向本安装位置的启动项。
- 安装目录附带面向用户的 `使用说明.md`，开始菜单提供“冰蓝桌面使用说明”入口。
- 卸载入口有三处：设置中心“通用”页“退出”分组中的“卸载冰蓝桌面”、开始菜单“卸载冰蓝桌面”，以及 Windows 设置 > 应用 > 已安装的应用。设置中心的入口只在程序目录中有 `unins000.exe` 时显示（免安装版和测试模式不显示），点击后先保存当前设置，成功后启动卸载程序并正常退出冰蓝桌面，恢复任务栏和桌面图标；卸载程序打开失败时在设置页说明原因并指向 Windows 设置。
- 安装、更新和卸载前，安装器请求冰蓝正常退出，等待正式实例释放互斥锁、目标目录中的主程序和提权助手退出。约 15 秒后仍在运行则停止操作，保留原程序文件。确认修改已保存后，可再次尝试。覆盖安装时再运行 `--restore-taskbar` 恢复任务栏和桌面图标后替换文件。恢复未完成时检查点保留，新版本启动时再次恢复。
- 覆盖安装只备份需要替换的程序文件、卸载程序和可确认归属的旧运行库。其他文件和子目录留在原处。若目标文件经过链接或遇到同名目录，安装停止。
- 从完整包切换到小安装包时，安装器按构建时生成的 .NET 运行库文件名和 SHA-256 核对旧文件。删除前再次核对原件与备份。若版本不同或文件已改动，保留文件并提示改用完整安装包。v0.2.63 和 v0.2.64 的过时运行库也按已知文件名和哈希清理。
- 安装完成后校验全部程序文件。校验失败时恢复原版本，恢复失败时备份保留在 `%LOCALAPPDATA%\BingLan-Rollback-*`。
- 安装完成后可直接启动冰蓝桌面。应用内更新在下载校验通过并成功保存当前设置后，以 `/SILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /UPDATE=1` 启动安装程序，带 `/UPDATE=1` 时装完自动重新打开冰蓝桌面。安装包不启用 RedirectionGuard；冰蓝桌面以普通权限启动时若检测到继承了该限制，会自动尝试以资源管理器为父进程重新启动以脱离该限制；若当时无法通过资源管理器拉起，或属于管理员启动与恢复辅助调用，则继续以当前进程运行。
- 卸载时等冰蓝和助手退出后，运行 `BingLan.exe --restore-taskbar` 撤销任务栏和清爽桌面改动，然后删除程序文件、快捷方式和启动项；恢复失败时提示用户在 Windows 设置和桌面右键菜单中手动恢复，并且不再询问删除个人数据，保留其中的恢复记录。
- 卸载最后询问是否删除个人数据 `%LOCALAPPDATA%\BingLanWidgets`（组件、待办、便签、文件映射、设置和备份），默认“否”；选择“是”时移到回收站。静默卸载（`/SILENT`、`/VERYSILENT`）始终保留数据。

应用内更新最多等待 60 秒确认新版已完成首次保存、异步启动并短时运行，确认后清理旧程序备份。首次保存失败会立即通过同名事件加 `.SaveFailed` 通知安装器，记录 `startup-save-failed`，保留旧程序备份并返回退出码 11。启动未确认时，安装器保留新版与旧程序备份，显示重新启动和覆盖安装的恢复方式，退出码为 11。新版启动可能已迁移个人数据，启动未确认时不自动切回旧程序。该确认用于检查本次启动，长期稳定性另行验收。

发布流程在完整包和小安装包构建后编译并运行 `installer/tests/PackageMaintenance.iss`。测试使用完整包的实际程序文件和小安装包的运行库清单，在临时目录里验证同名冲突、二次校验、安装中断回退、根目录与子目录文档保留。

`installer/tests/Upgrade.ps1` 仅在 GitHub 托管的 Windows 运行器中执行。它校验并安装正式版 v1.3.1，运行旧版后按应用内更新参数启动候选安装包，检查启动确认、重开、配置迁移、便签、提醒、收纳盒映射和源文件哈希。检查更新按钮与线上下载入口单独验证。

`installer/tests/FreshInstall.ps1` 在独立的 GitHub 托管 Windows 运行器中检查完整安装包，要求系统区域为 en-US、ANSI 代码页为 1252。脚本核对下载产物的 SHA-256，验证全新安装、中文文件名、默认启动项和首次运行，然后启用完全隐藏，确认任务栏已隐藏、恢复记录和守护进程已生成，再从运行状态静默卸载。卸载后检查任务栏可见且可交互、程序和守护进程退出、启动项移除、个人数据保留。该任务与升级检查使用不同的运行器，全部通过后才创建草稿 Release。测试日志保留 3 天。

更新安装日志保存在 `%LOCALAPPDATA%\BingLanWidgets\update-install-*.log`，启动与异常记录分别在同目录的 `startup.log`、`crash.log`。诊断包只附带 `update-status.log` 中固定的安装结果，原始安装日志可能包含文件路径和命令行，保留在本机。启动未确认的程序备份保留在 `%LOCALAPPDATA%\BingLan-Rollback-*`，排查结束后可手动清理。

## 依赖记录

### Dock 原生毛玻璃

| 项目 | 内容 |
| --- | --- |
| 依赖 | 自有原生 C++/WinRT 组件 `BingLan.Composition.dll`（编译期使用 Windows SDK 头文件，无托管 WinRT 投影包） |
| 用途 | Windows Composition 背景画刷与圆角几何裁剪；Dock 和隐藏把手共用一个适配实现 |
| 许可证 | 项目自有代码；构建期引用 [Windows SDK 许可](https://aka.ms/WinSDKLicenseURL)，程序目录附带第三方组件说明 |
| 打包体积 | `BingLan.Composition.dll` 约 191 KiB（静态链接 `/MT`）；自包含发布目录约 150 MiB（含调试符号） |
| 运行时成本 | 玻璃可见时由系统合成层处理实时背景；动画期间跟随 WPF 渲染节拍提交几何，智能隐藏时隐藏并复用合成背板（显示器、DPI、DWM 变化或休眠恢复时重建） |
| 可替代方案 | 原半透明 WPF 表面；WCA 实验无法同时满足裁剪与形变需求，正式版不使用 WCA |
| 兼容与回退 | Windows 11、系统透明效果开启时尝试创建；Windows 10、高对比度、透明效果关闭或合成失败时恢复半透明表面 |

| 项目 | 内容 |
| --- | --- |
| 依赖 | Inno Setup 6.7.3 或 7（构建工具，不随应用分发） |
| 用途 | 生成安装程序：文件安装、快捷方式、启动项、卸载和数据保留询问 |
| 许可证 | Inno Setup License：允许包括商业用途在内的任何用途；官方请求商业用户购买许可证，但不强制，个人和非商业使用免费 |
| 打包体积 | 完整安装包包含 .NET 10 WPF 运行时，文件大小见发布页 |
| 运行时成本 | 无，Inno Setup 只在构建时使用 |
| 可替代方案 | MSI（开发机上 Windows Installer 对按用户安装报错 2503，无法使用）；依赖框架的发布已作为小安装包提供（缺运行库时需管理员权限安装微软运行库），完整安装包仍是默认；MSIX（需要代码签名证书） |

### 内置字体

| 项目 | 内容 |
| --- | --- |
| 依赖 | 得意黑 Smiley Sans v2.0.1（`SmileySans-Oblique.ttf`）；Jost 3.5（Thin、Light、Book、Medium 四个静态字重）；Quicksand（Light、Regular、Bold 三个静态字重，取自 andrew-paglinawan/QuicksandFamily 的 `fonts/statics`）；Abril Fatface（`AbrilFatface-Regular.ttf`，取自 google/fonts 的 `ofl/abrilfatface`） |
| 用途 | 字体选择器里的内置字体：得意黑用于中文标题和问候语，Jost 的细字重用于大号时钟，Quicksand 用于圆润的英文和数字，Abril Fatface 是 Bodoni 风格的衬线标题字，配合斜体用于“TODAY”这类英文标题 |
| 许可证 | 四者均为 SIL Open Font License 1.1，允许随软件分发；不单独出售字体文件，不改名再分发。许可证原文随程序安装到 `字体许可` 文件夹，源文件位于 `src/BingLan.App/Assets/Fonts/LICENSE-*.txt` |
| 打包体积 | 约 3.4 MB（得意黑 2.6 MB，其余 0.8 MB），以资源形式编入 `BingLan.dll` |
| 运行时成本 | 只在卡片选用时由 WPF 从程序资源加载；不安装到 Windows，不影响其他软件 |
| 可替代方案 | 中文正文字体（如霞鹜文楷、思源黑体）单个字重 10–25 MB，体积过大未纳入；WPF 不支持可变字体的字重轴，因此使用静态字重文件 |

<div align="center">

<img src="docs/images/icon.png" width="76" height="76" alt="BingLan Desktop Icon">

# BingLan Desktop

**A messy desktop, tidy and good-looking in one click.** For Windows 11, free for personal use.

[Website & Demo](https://binglan.win) · [Download v1.8.0](https://github.com/keros68/binglan/releases/tag/v1.8.0) · [User Guide (ZH)](docs/USER-GUIDE.md) · [Development (ZH)](docs/DEVELOPMENT.md) · [简体中文](README.md)

</div>

<p align="center">
  <img src="docs/images/before-after.webp" width="860" alt="The same desktop before and after: scattered icons filed into boxes, with the clock, weather, performance, spectrum and dock in place">
</p>

- **One click**: apply the author's look under "桌面方案". Desktop files and apps are filed into boxes, and the cards, top bar and dock fall into place.
- **Applying the layout keeps files in place.** BingLan backs up your settings first, so you can undo the layout in one click.
- **Restored on exit**: no administrator rights needed; the taskbar and desktop icons come back when the app exits.

The picture shows the real interface with sample files.

BingLan Desktop (冰蓝桌面) is a .NET 10 / WPF app that provides desktop cards, file groups, a dock, and taskbar styling in one process with one settings window. Core features need no administrator rights, and the taskbar and desktop icons are restored on exit. Demo and mirror downloads: **[binglan.win](https://binglan.win)**.

The interface is in Simplified Chinese. For features in a released build, see the guide included in its download.

## New in the development build

- **Search and file handoff**. Search for an app by initials such as `vsc` or type `timer 10` in the Overview Card. Collect files from several folders in the temporary stash and drag them out together. Exiting BingLan clears the list and leaves the files in place.
- **Window previews**. Hold a file over a Dock icon, then over a thumbnail to bring that window forward. Keep dragging into the app to drop the file. Drag the thumbnail itself to move a restored window to another monitor.
- **Optional layouts**. Group Dock buttons into segments or let the top-bar clock show your active timer, to-do count and brief volume or brightness feedback.

## Features

- **Desktop cards**: clock with optional seconds and lunar date, weather with color icons for day and night, CPU / RAM / network, and an audio spectrum that can follow the Dock at the bottom of the screen. The time, weather and performance cards can snap to small, standard or large tiles with several styles each; optional peripheral-battery and timer cards (countdown, pomodoro, repeating reminders), off by default. Cards stay on the desktop layer and remain visible after `Win+D`.
- **To-dos & notes**: today's list and a 1–5-week lunar calendar with deadlines, opt-in due-time reminders, linked files, and carry-over of unfinished items; copy a weekly report or export a date range.
- **File groups**: Sort desktop files and apps by type. Collect all documents together or pick Word, Excel, PowerPoint, TXT, and PDF separately. With original file deletion enabled, Ctrl-click individual items or Shift-click a range, then press Delete to confirm moving them to the Recycle Bin. Boxes can fold, dock to screen edges, or merge into stacked sections or tabs. They support image thumbnails and live folder views. Right-click a subfolder to browse it inside the box. Double-click to open it in File Explorer. Right-click to choose another app to open a file. You can hide native desktop icons. In the “未归类” box, drag files over the center of a folder and wait for the move prompt. Release and confirm to move the original files. Press `Ctrl+Z` in File Explorer to undo the move.
- **Dock & Overview Card**: Find Microsoft Store apps without Start menu shortcuts in the Overview Card and the Dock app picker. Pin apps and folders, see running state and window thumbnails, adjust Dock padding from 0 to 12 DIP per side (default 5), and use smart hide; an optional control center at either end of the Dock (WLAN, Bluetooth, live volume, brightness, shutdown timer, tray icons) and widgets (weather, date and time with optional seconds, CPU and network speed), off by default; the Overview Card (`Ctrl+Alt+F`) gathers app categories, favorite folders, and local search; an optional resident card keeps an app icon board on the desktop (off by default). In My Groups, select a group and choose Add app to include a local executable or shortcut. On the Apps tab, use Manage to create, rename, reorder, delete, or restore categories. Right-click an app to change its category. When the bottom Dock is always visible, you can move the entire gap below it so it sits flush against maximized windows. To pin a running app, right-click it or drag it onto an icon in the pinned section. For supported desktop apps pinned to the Dock, right-click the icon and choose Run as administrator to request elevation for that launch. Right-click the pinned Recycle Bin to empty it with Windows confirmation. Deleting a category leaves the apps, files, and shortcuts intact.
- **Top bar & taskbar**: the top bar shows volume, battery, network, IME and peripheral battery levels. Select **+** in the to-do list on the top bar to add a task for today. Text and icons on the full-width bar adapt to the background by default. You can also set them to white or dark in **顶部信息条 → 外观与高度 → 文字与图标颜色**. The layout editor lets you show or hide the BingLan menu button on the left. The taskbar can be transparent, blurred, smart-hidden, or fully hidden. On Windows 11, blur follows the content behind the taskbar in real time. If blur or transparency is unavailable, BingLan keeps the default taskbar appearance. To fully hide it, keep either the Dock Control Center or the top bar tray enabled. If hiding the taskbar times out after the PC wakes up or the display configuration changes, BingLan restores the Windows taskbar and retries up to twice. It also retries up to twice if the recovery helper exits unexpectedly. In the Dock Control Center, select Edit to add a shortcut to Windows Notification Center. You can hide the top bar when desktop icons are visible. BingLan pauses full taskbar hiding during that time to keep the Windows tray accessible. On Windows 11 x64, the top bar and Dock Control Center share a tray panel for pinned and hidden apps. In the classic tray, each app name appears alongside its icon or, if unavailable, the first character of its name. Left-click for the single-click action or right-click for its menu. Choose **打开 Windows 托盘** to access the Windows tray directly.
- **Window switching** lets each Dock show windows from its own monitor. An optional Recent Windows button previews up to six windows. The Dock restores WeChat, QQ, TIM, Feishu, WeCom and DingTalk from the tray. It opens the account with an alert, then falls back to the last account you used. If neither is clear, you can choose a tray icon. To start another instance, right-click the app icon and select **启动新实例** (Start new instance).
- **Timer reminders** support check-ins and independent cycles of up to 30 days per reminder. Automatic starts are optional and respect quiet hours.
- **Appearance & settings**: light glass, dark glass, and clear materials, frosted or translucent cards, the one-column Snow layout, a one-click author's look that can be undone, per-monitor layouts, theme export without personal data, and settings search (`Ctrl+F`). With text color set to Auto, file boxes, to-do cards, and notes adjust their text and borders to the static wallpaper beneath each card and the card background.

With **始终显示** (Always show) selected, the full-width top bar checks its reserved space after wake or a display change and tries to restore it if needed.

The top bar and battery card hide Bluetooth devices that Windows reports as disconnected. They can optionally read a local [Octans file](docs/USER-GUIDE.md#octans-外设电量) for 2.4 GHz peripherals. This is off by default. See the [User Guide (Chinese)](docs/USER-GUIDE.md) for full details.

<p align="center">
  <img src="docs/images/settings.png" width="760" alt="BingLan Desktop settings: desktop scheme page">
</p>

<p align="center">
  <img src="docs/images/materials.png" width="840" alt="Built-in card materials in BingLan Desktop: light glass, dark glass, and recommended clear look">
</p>

## Download & quick start

- **Website**: **[binglan.win](https://binglan.win)** (direct mirror downloads for installer and portable builds).
- **GitHub Releases**: [v1.8.0](https://github.com/keros68/binglan/releases/tag/v1.8.0) · [Installer](https://github.com/keros68/binglan/releases/download/v1.8.0/BingLan-Setup-1.8.0.exe) · [Portable](https://github.com/keros68/binglan/releases/download/v1.8.0/BingLan-1.8.0-portable.zip) · [Online installer](https://github.com/keros68/binglan/releases/download/v1.8.0/BingLan-OnlineSetup-1.8.0.exe) · `SHA256SUMS.txt`

1. **Install or extract**: the installer installs per-user without admin rights; the portable ZIP runs directly via `BingLan.exe`. Both bundle the .NET runtime and are not code-signed yet, so Windows prompts on first run. From 1.2.0 there is also a small online installer, `BingLan-OnlineSetup-x.y.z.exe` (no bundled .NET runtime): if the .NET 10 Desktop Runtime is missing, it downloads it from Microsoft and asks once for administrator rights to install it.
2. **Configure**: on first launch, a short guide sets the desktop scheme, card material, and weather city; open Settings later from the tray icon or any card's right-click menu.
3. **Update & uninstall**  In-app updates show the average download speed and let you cancel. After a brief interruption, BingLan tries to resume the download. Uninstall from Settings or the Start menu. For portable builds, exit the app and extract the new ZIP over the same folder. Data lives in `%LOCALAPPDATA%\BingLanWidgets`.

Requires Windows 11 x64 (Windows 10 2004+ also runs, though taskbar styling is not yet verified on real Windows 10 hardware and Settings omits Mica).

## Privacy & boundaries

- **Local only**: no telemetry; to-dos, notes, timer history, file paths, and pinned app entries stay in `%LOCALAPPDATA%\BingLanWidgets`; live window titles are neither persisted nor written to diagnostic logs.
- **Manual weather city**: no IP or device geolocation ([city data sources & licenses](docs/CITY-DATA.md#在线搜索数据)).
- **Original files**: adding, sorting, or removing items changes mappings only; renaming an original (F2) is a separate menu action; deleting originals is opt-in and always asks first.
- **Optional update checks**: checks once daily via `dl.binglan.win` (falling back to GitHub) without sending personal data; toggleable in General settings.

## Build from source

Requires the .NET 10 SDK and PowerShell 7; packaging also needs Inno Setup 6 and the Visual Studio 2022 C++ build tools.

```powershell
dotnet build .\BingLan.slnx -c Release
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.8.0
```

See [Development notes (Chinese)](docs/DEVELOPMENT.md) and [Installer guide (Chinese)](docs/INSTALLER.md) for details.

## License

[PolyForm Noncommercial 1.0.0](LICENSE), Copyright © 2026 keros68. Free for personal learning, research, and other noncommercial use; commercial use requires a separate licence. Third-party fonts and notices are listed in [NOTICE](NOTICE.md).

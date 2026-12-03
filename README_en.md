<div align="center">

<p align="center">
  <img src="docs/images/brand-header.png" width="880" alt="BingLan Desktop: desktop info cards, to-dos with weekly calendar, file groups, and dock for Windows 11">
</p>

# BingLan Desktop

[Website](https://binglan.win) · [简体中文](README.md) · [Download](https://binglan.win) · [Get started](#get-started) · [User guide (Chinese)](docs/USER-GUIDE.md) · [Development (Chinese)](docs/DEVELOPMENT.md) · [License](#license)

**Manage desktop info cards, to-dos, file groups, a dock, and the taskbar on Windows 11 from one app.**

</div>

BingLan Desktop (冰蓝桌面) is a Windows 11 desktop companion built with .NET 10 and WPF. It replaces separate tools for desktop info widgets, file organizing, a dock, and taskbar styling. The desktop modules share a main process, one tray icon, and one settings window.

<p align="center">
  <img src="docs/images/desktop.jpg" alt="BingLan desktop: quick launch, folded file groups, centred clock, performance and weather, to-dos, greeting, and the dock">
</p>

## Features

- **System tray**: On Windows 11, clicking the top-bar tray button opens Explorer's native overflow popup relocated right beside the button (with DWM shadow compensation, bottom-bar flip, multi-monitor clamping), preserving native icon rendering and right-click menus; clicking again dismisses it. While the native taskbar is fully hidden, clicking opens BingLan's tray panel directly, which lists both the icons pinned to the taskbar and the overflow icons; the first time it opens it fills in the overflow icons by itself without showing the native taskbar. When no overflow chevron is available or native invocation fails, x64 falls back to BingLan's tray panel automatically. Right-clicking the tray button opens BingLan's tray panel or Windows taskbar settings; while the native taskbar is fully hidden it instead offers the native Windows tray (the taskbar is revealed temporarily while the overflow is open), Windows taskbar settings, and temporary native taskbar reveal. Multi-instance unread alerts such as dual WeChat continue to focus directly or highlight in BingLan's tray panel.
- **Audio spectrum**: Enable the spectrum in Desktop Cards. By default, a thin horizontal line rests on the desktop when playback is silent. During playback, bars rise from the line, with bass in the center and higher notes toward the edges. You can also choose mirrored bars or a continuous curve that fades out during silence. Both bar styles support live width adjustment from 25% to 80%, with a default of 40%. Audio is processed locally.
- **Desktop info**: time and date, greeting, weather, and CPU / RAM / network are separate cards, each with its own font, size, colour, and position; the clock card offers four layout presets (classic, minimal digits, date poster, and vertical digits) with settings for horizontal alignment, 12/24-hour time, and date visibility. The greeting card can show just your name. Cards sit on the desktop layer, never cover other app windows, and stay visible after Win+D.
- **To-dos and notes**: the to-do card switches between today's list and a 1–5-week calendar with lunar dates; both share the same tasks, and the card folds to a title bar showing the open count (or all-done status once finished). Supports deadlines with optional times, events, countdowns, linked files, per-task cross-day persistence, optional card-level incomplete carry-over, and deadline highlights. Notes support multiline text.
- **File groups**: map desktop files, folders, and apps into boxes, sorted by type automatically, foldable to a title bar showing the item count, with optional 5-second mouse-leave auto-collapse, automatic temporary hiding of lower overlapped boxes while an expanded box covers them, idle full-transparency hover-reveal, and multi-tab grouped boxes (left vertical tab strip, drag-to-merge, hover/drag-hover tab switching, detach/split), multi-select, bulk remove, drag-to-reorder within a box, and move between boxes/tabs. Boxes can open upward with the title bar at the bottom. Auto-refresh preserves manual removals from a box. Hiding Windows desktop icons watches the desktop to keep unassigned items visible in a frameless icon-only Unclassified area (without forcing automatic routing into ordinary boxes unless auto-refresh is turned on). Boxes record paths only and never move original files. Deleting originals is an optional setting, off by default; each deletion asks first and goes to the Recycle Bin.
- **Quick launch**: a row of icons for This PC, Desktop, Documents, Downloads, Pictures, and the Recycle Bin by default. Icons, names, and targets are customizable. Drag entries in the settings list to reorder them. Turning the row off in Desktop components keeps it hidden after restart.
- **BingLan Overview Card** places Apps, Files, and My Groups side by side at the top and remembers the last active tab. Apps uses 7 general categories (auto-folding sparse categories under 3 items into Other) plus an A–Z toggle and manual recategorization; Files brings together common places, desktop file groups, toggleable Windows Recent items, file-type filters, inline read-only folder browsing, and grid/list views; My Groups mixes apps, files, and folders. Supports cross-type search, pinning to the Dock, sending to file groups, and clear/frosted glass. Turn it on or off in Settings → Top & bottom bars → BingLan Overview Card.
- **Dock**: Pinned apps show a running dot in place by default. An optional setting moves running pinned apps past the separator alongside other running apps and returns them to their pinned position when they exit. WeChat and QQ remain marked as running in the system tray. The Dock supports unread badges, window switching, and live hover window previews (single-host DWM thumbnails on Windows 11 native Acrylic, preserving DWM surfaces for minimized/background windows and supporting direct single-window close via card `×` button or middle-click, on by default and compatible with hover magnification). The Start menu, BingLan Overview Card, and Show desktop buttons can each be hidden. An optional Quick Settings button opens the Windows panel for volume, network, and Bluetooth. The Dock yields when it overlaps the active Windows taskbar or tray popup. A reserved Dock can stay collapsed while any window on its screen is maximized, even after you switch focus. Drag a program, file, or folder onto empty dock space to pin it, or drop files onto an app icon to open them with that app (hovering for ~0.5 s over a running app raises its window). When apps do not fit, icons shrink and the dock scrolls horizontally. With smart hide, it collapses into a draggable handle and expands on hover or file drag. When an elevated app cannot be brought to the foreground from standard permissions, the Dock shows an inline hint with a one-click temporary native taskbar reveal (when full-hide is active); if BingLan itself is running elevated, General settings offers one-click relaunch as standard user.
- **Taskbar**: default, transparent, blurred, or auto-hide. With the top bar and its tray module enabled, the Windows taskbar page can also hide the native taskbar completely. It reappears while Windows panels are open and returns to its original settings when BingLan exits.
- **Taskbar position**: change the side in Windows Settings. BingLan adjusts its bars to the usable space on each screen.
- **Top bar**: a full-width status bar placed at the top of the screen by default, with a bottom-edge option, showing time, to-do summary, weather, performance, battery (with scheduled non-forced shutdown presets, custom duration, live countdown, and cancel in the power flyout), volume (with output & input device switching, per-app mixer, wheel volume, and middle-click mute), network (with an icon-only option), input method, and app-icon attention alerts, with a search field. Searches desktop entries, Start-menu apps, and files indexed by Windows; supports pinyin initials and a global hotkey (Ctrl+Alt+F by default); Everything integration is optional. An optional "Apple-style" desktop mode is available.
- **Peripheral battery**: enable the module in Top bar settings and select a separately installed or extracted `BatteryHub.exe`. The bar shows battery levels for supported peripherals. Click the module for connection details and a manual refresh. The program path stays on this device. [BatteryHub downloads](https://github.com/ekmope/BatteryHub/releases)
- **Multiple monitors**: cards remember a position for each monitor setup. When an external monitor is unplugged, cards move onto the remaining screens and return to their places when it is plugged back in.
- **Look**: light glass, dark glass, or no backing with a one-click recommended clear look; four layout presets for landscape and portrait; optional grid snapping; read-only import of fonts and colours from a Rainmeter skin. Themes can be exported and shared without names, cities, to-dos, or file paths.
- **Settings**: five pages (Desktop scheme, Appearance, Desktop components, Top & bottom bars, General) with search (Ctrl+F).

<p align="center">
  <img src="docs/images/materials.png" width="860" alt="Three built-in card materials in BingLan Desktop: light glass, dark glass, and recommended clear look">
</p>

See the [user guide (Chinese)](docs/USER-GUIDE.md) for details.

<p align="center">
  <img src="docs/images/settings.png" width="760" alt="BingLan settings: desktop scheme page, five-page navigation and settings search">
</p>

The interface is in Simplified Chinese.

## Get started

Stable version: [v0.9.4](https://github.com/keros68/binglan/releases/tag/v0.9.4) · [Website](https://binglan.win) · [Installer](https://github.com/keros68/binglan/releases/download/v0.9.4/BingLan-Setup-0.9.4.exe) · [Portable](https://github.com/keros68/binglan/releases/download/v0.9.4/BingLan-0.9.4-portable.zip).

1. Open [binglan.win](https://binglan.win) or [GitHub Releases](https://github.com/keros68/binglan/releases/latest) and download `BingLan-Setup-*.exe` (installer) or `BingLan-*-portable.zip` (portable).
2. Installer: run it — it installs for the current user and needs no administrator rights. Portable: unzip anywhere and run `BingLan.exe` inside. Both include the .NET runtime and are not code-signed yet, so Windows asks for confirmation on first run.
3. Portable: to update, download the new ZIP from [GitHub Releases](https://github.com/keros68/binglan/releases/latest), exit BingLan, then unzip it over the same folder. When Settings shows “获取免安装版”, that button opens the release page. Settings are stored in `%LOCALAPPDATA%\BingLanWidgets`.
4. On first launch, pick a layout and your common apps. Settings open from the tray icon or any card's right-click menu.
5. Uninstall (installer version): click “卸载…” at the bottom of Settings → 通用设置, or search the Start menu for “卸载冰蓝桌面”. Portable: exit the app and delete its folder.

Requires Windows 11 x64. Windows 10 version 2004 or later also works. The taskbar styles (transparent, blur, auto-hide) are implemented for it but not yet verified on a real Windows 10 machine, and the settings window has no Mica material. See the [user guide (Chinese)](docs/USER-GUIDE.md) for details.

## Privacy

- No telemetry. To-dos, notes, file paths, app lists, and window titles stay on this computer under `%LOCALAPPDATA%\BingLanWidgets`.
- Choose a weather city by submitting a search. If the bundled offline list has no match, BingLan sends the search term to Open-Meteo and tries OpenStreetMap Nominatim if the first search fails or finds nothing. Open-Meteo forecasts use only the coordinates of the selected city. BingLan does not use your IP address or device location to determine where you are. [City data sources and licenses](docs/CITY-DATA.md#在线搜索数据)
- Once a day the app checks the release mirror (`dl.binglan.win`, falling back to GitHub Releases) for the latest version number without sending personal data (can be turned off under Settings → 通用设置). A new version is only announced; you decide whether to download and install it.
- Adding, sorting, or removing items in a file group changes only the mapping. Original files are never moved, renamed, or deleted.

## Build from source

Requires the .NET 10 SDK and PowerShell 7. Building the installer also needs Inno Setup 6 and the Visual Studio 2022 C++ build tools.

```powershell
dotnet build .\BingLan.slnx -c Release
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
pwsh -NoProfile -File .\installer\build.ps1 -Version 0.9.4
```

Full test commands, the technical design, and the current implementation are in the [development notes (Chinese)](docs/DEVELOPMENT.md); installer details are in [docs/INSTALLER.md](docs/INSTALLER.md).

## License

[PolyForm Noncommercial 1.0.0](LICENSE), Copyright © 2026 keros68. Free for personal learning, research, and other noncommercial use; commercial use requires a separate licence. Bundled fonts and other third-party content are listed in [NOTICE](NOTICE.md).

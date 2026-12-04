<div align="center">

<img src="docs/images/icon.png" width="76" height="76" alt="BingLan Desktop Icon">

# BingLan Desktop

**Manage desktop info cards, to-dos, file groups, a dock, and the taskbar on Windows 11 from one lightweight app.**

[Website & Demo](https://binglan.win) · [Download v0.9.14](https://github.com/keros68/binglan/releases/tag/v0.9.14) · [User Guide (ZH)](docs/USER-GUIDE.md) · [Development (ZH)](docs/DEVELOPMENT.md) · [简体中文](README.md)

</div>

<p align="center">
  <img src="docs/images/desktop.jpg" alt="BingLan Desktop: top bar, folded file groups and to-dos, centered clock and weather, live audio spectrum, quick launch, and glass dock">
</p>

BingLan Desktop (冰蓝桌面) is built with .NET 10 and WPF to replace separate tools for desktop widgets, file organizing, a dock, and taskbar styling in a single process and settings window. Core features require no administrator rights and restore the native taskbar and desktop icons on exit. Live demo and mirror downloads are available at **[binglan.win](https://binglan.win)**.

*The app interface is in Simplified Chinese.*

## Core modules

- **Desktop info & audio spectrum**: independent cards for clock/lunar date (4 presets), greeting, weather, CPU / RAM / network, and a local real-time audio spectrum. Cards stay on the desktop layer without covering normal windows and remain visible after `Win+D`.
- **To-dos & notes**: switch between today's list and a 1–5-week lunar calendar with deadlines, linked files, and incomplete-task carry-over (on by default), and right-click copy of this/last week's report as text, alongside multiline sticky notes.
- **File groups & clean desktop**: organize files and apps into foldable, auto-hiding, edge-docking, idle-transparent, or multi-tab boxes with a global peek hotkey; optionally hide native desktop icons while keeping unassigned items accessible. Records paths only and never moves or deletes originals by default.
- **Dock & Overview Card**: pinned/running apps, tray running indicators, unread badges, live DWM hover window previews, optional magnification, smart hide, and drag-and-drop launch; the Overview Card (`Ctrl+Alt+F`) unifies app categories, favorite folders, and local search (optional Everything); icon size is adjustable (small/standard/large) on the card and in file boxes, and pictures in file boxes show thumbnails with a hover preview.
- **Top bar, tray & taskbar**: top or bottom full-width bar (optionally hidden while desktop icons are visible) with built-in volume, power (scheduled non-forced shutdown & optional sleep/confirmed restart/shutdown button), network, IME, peripheral battery ([BatteryHub](https://github.com/ekmope/BatteryHub/releases) or read-only local MyFinder cache), and system tray flyouts; taskbar supports transparent, blur, smart hide, and full hide with automatic tray icon syncing.
- **Appearance, multi-monitor & settings**: light glass, dark glass, and borderless clear presets, read-only font/color import from Rainmeter skins, per-monitor layouts, sanitized theme export, global hotkey recording, and settings search (`Ctrl+F`).

See the [User Guide (Chinese)](docs/USER-GUIDE.md) for full details.

<p align="center">
  <img src="docs/images/settings.png" width="760" alt="BingLan Desktop Settings (0.9.4): desktop scheme page, quick task actions, and sidebar navigation">
</p>

<p align="center">
  <img src="docs/images/materials.png" width="840" alt="Built-in card materials in BingLan Desktop: light glass, dark glass, and recommended clear look">
</p>

## Download & quick start

- **Website**: **[binglan.win](https://binglan.win)** (direct mirror downloads for installer and portable builds).
- **GitHub Releases**: [v0.9.14](https://github.com/keros68/binglan/releases/tag/v0.9.14) · [Installer](https://github.com/keros68/binglan/releases/download/v0.9.14/BingLan-Setup-0.9.14.exe) · [Portable](https://github.com/keros68/binglan/releases/download/v0.9.14/BingLan-0.9.14-portable.zip) · `SHA256SUMS.txt`

1. **Install or extract**: the installer installs per-user without admin rights; the portable ZIP runs directly via `BingLan.exe`. Both bundle the .NET runtime and are not code-signed yet, so Windows prompts on first run.
2. **Configure**: pick a desktop scheme on first launch, then open Settings anytime from the tray icon or any card's right-click menu.
3. **Update & uninstall**: installer builds support in-app updates and uninstall via Settings or the Start menu; portable builds update by exiting the app and extracting the new ZIP over the same folder. Data lives in `%LOCALAPPDATA%\BingLanWidgets`.

Requires Windows 11 x64 (Windows 10 2004+ also runs, though taskbar styling is not yet verified on real Windows 10 hardware and Settings omits Mica).

## Privacy & boundaries

- **Local only**: no telemetry; to-dos, notes, file paths, app lists, and window titles stay in `%LOCALAPPDATA%\BingLanWidgets`.
- **Manual weather city**: no IP or device geolocation ([city data sources & licenses](docs/CITY-DATA.md#在线搜索数据)).
- **Non-destructive file groups**: adding, sorting, or removing items changes mappings only; deleting originals is opt-in and always asks first.
- **Optional update checks**: checks once daily via `dl.binglan.win` (falling back to GitHub) without sending personal data; toggleable in General settings.

## Build from source

Requires the .NET 10 SDK and PowerShell 7; packaging also needs Inno Setup 6 and the Visual Studio 2022 C++ build tools.

```powershell
dotnet build .\BingLan.slnx -c Release
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
pwsh -NoProfile -File .\installer\build.ps1 -Version 0.9.14
```

See [Development notes (Chinese)](docs/DEVELOPMENT.md) and [Installer guide (Chinese)](docs/INSTALLER.md) for details.

## License

[PolyForm Noncommercial 1.0.0](LICENSE), Copyright © 2026 keros68. Free for personal learning, research, and other noncommercial use; commercial use requires a separate licence. Third-party fonts and notices are listed in [NOTICE](NOTICE.md).

# 第三方内容与组件说明

冰蓝桌面的源码由 keros68 编写，按 [PolyForm Noncommercial 1.0.0](LICENSE) 授权。以下第三方内容与系统接口随程序或仓库分发，各自适用原许可证，不受上述许可证约束。

## Windows SDK 原生头文件与系统接口

- 组件：Windows 10/11 SDK C++/WinRT 头文件（构建时编译为自有 `BingLan.Composition.dll` 与 `BingLan.Taskbar.Xaml.dll`）。
- 用途：访问系统自带的 Windows Composition 为 Dock 与隐藏把手绘制实时背景模糊和圆角，在经验证版本上适配任务栏背景，并通过 Windows UI Automation 打开通知图标的原生菜单。
- 随程序分发：仅包含项目自有原生组件 `BingLan.Composition.dll`、`BingLan.Taskbar.Xaml.dll` 和 `BingLan.TrayContextNative.dll`（静态链接 `/MT`，不分发 `Microsoft.Windows.SDK.NET.dll`、`WinRT.Runtime.dll`、WinUI 或 Win2D）。
- 许可：Windows SDK 许可（<https://aka.ms/WinSDKLicenseURL>）。

Windows Composition 由操作系统自身提供；应用不读取或上传背景像素。

## 内置字体

字体文件和许可证原文位于 `src/BingLan.App/Assets/Fonts/`，安装后许可证复制到程序目录的 `字体许可` 文件夹。字体只从程序资源加载，不安装到 Windows。

| 字体 | 来源 | 版权 | 许可证 |
| --- | --- | --- | --- |
| 得意黑 Smiley Sans（`SmileySans-Oblique.ttf`） | [atelier-anchor/smiley-sans](https://github.com/atelier-anchor/smiley-sans)（https://atelier-anchor.com） | Copyright (c) 2022–2024 atelierAnchor | SIL Open Font License 1.1（`LICENSE-SmileySans.txt`） |
| Jost（`Jost-200-Thin.ttf`、`Jost-300-Light.ttf`、`Jost-400-Book.ttf`、`Jost-500-Medium.ttf`） | [indestructible-type/Jost](https://github.com/indestructible-type/Jost) | Copyright 2020 The Jost Project Authors | SIL Open Font License 1.1（`LICENSE-Jost.txt`） |
| Quicksand（`Quicksand-Light.ttf`、`Quicksand-Regular.ttf`、`Quicksand-Bold.ttf`） | [andrew-paglinawan/QuicksandFamily](https://github.com/andrew-paglinawan/QuicksandFamily) | Copyright 2011 The Quicksand Project Authors | SIL Open Font License 1.1（`LICENSE-Quicksand.txt`） |
| Abril Fatface（`AbrilFatface-Regular.ttf`） | [TypeTogether](https://www.type-together.com)（[google/fonts](https://github.com/google/fonts/tree/main/ofl/abrilfatface)） | Copyright (c) 2011 TypeTogether | SIL Open Font License 1.1（`LICENSE-AbrilFatface.txt`） |

## 二维码生成（ZXing.Net）

- 组件：[ZXing.Net](https://github.com/micjahn/ZXing.Net) 0.16.9（NuGet 包 `ZXing.Net`）。
- 用途：在线音乐扫码登录时，把跟班返回的登录 URL 在本地编码成二维码图显示（仅生成，不做识别）。
- 许可：Apache License 2.0（Copyright ZXing.Net 项目贡献者）。

## 内置城市数据

`src/BingLan.Core/Assets/city-library.cn.json` 内置国内省、市、区县名称与坐标，用于天气城市离线搜索，作为程序资源加载。来源、生成脚本与已知边界见 [docs/CITY-DATA.md](docs/CITY-DATA.md)。

| 内容 | 来源 | 许可证 |
| --- | --- | --- |
| 省市区县名称与层级 | [mumuy/data_location](https://github.com/mumuy/data_location) | MIT |
| 地名经纬度 | [pyecharts](https://github.com/pyecharts/pyecharts) `city_coordinates.json` | MIT |

## 文档展示图背景

`docs/images/brand-header.png` 与 `docs/images/materials.png` 中的冰蓝渐层背景均由仓库脚本通过矢量渐变与几何图形自行绘制，不含第三方图片资产。

## 参考过的项目

产品设计参考过 Rainmeter、Pogget、Nexus Dock 和 TranslucentTB 等工具的行为，仓库中没有复制它们的代码或素材。“从 Rainmeter 皮肤导入外观”只在用户本机读取所选皮肤的文字设置，不随程序分发任何皮肤内容。

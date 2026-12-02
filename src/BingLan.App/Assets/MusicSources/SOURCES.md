# 音乐平台官方图标来源留痕（2026-12-02）

歌曲行平台图标一律用官方品牌图标原图，不再手绘。处理口径统一：
各平台 artwork 原图（512×512）等比缩放为 96×96 PNG，iOS 口径圆角
alpha 裁剪（半径 22/96），满幅无额外留白，显示端 Image Stretch=Uniform
等比呈现，不拉伸变形。

除 Jamendo 外，全部取自 Apple App Store 官方上架图标：经 iTunes
Search API（itunes.apple.com/search）核对 trackName/artist 后取
artworkUrl512。逐项如下（trackId ＝ App Store 应用 ID）：

| key | 平台 | trackId | artworkUrl512 |
|---|---|---|---|
| soda | 汽水音乐 | 1605585211 | https://is1-ssl.mzstatic.com/image/thumb/Purple211/v4/af/bf/4e/afbf4edc-202a-d779-fa55-3a7c6eb56261/AppIcon-0-0-1x_U007epad-0-1-0-85-220.png/512x512bb.jpg |
| netease | 网易云音乐 | 590338362 | https://is1-ssl.mzstatic.com/image/thumb/Purple221/v4/17/c6/ce/17c6ce15-4a59-47ec-949f-7b1eb2380c9e/appIconNew-0-0-1x_U007epad-0-1-0-85-220.png/512x512bb.jpg |
| qq | QQ音乐 | 414603431 | https://is1-ssl.mzstatic.com/image/thumb/Purple211/v4/2a/3d/45/2a3d45c5-29ee-eb11-9360-ac7b7839df9d/AppIcon-0-0-1x_U007epad-0-1-0-sRGB-85-220.png/512x512bb.jpg |
| kugou | 酷狗音乐 | 472208016 | https://is1-ssl.mzstatic.com/image/thumb/Purple211/v4/57/74/bd/5774bd85-6f8b-1efb-11b0-6ebf3ac02e5c/AppIcon-0-0-1x_U007epad-0-1-85-220.png/512x512bb.jpg |
| migu | 咪咕音乐 | 725215315 | https://is1-ssl.mzstatic.com/image/thumb/Purple211/v4/41/90/75/41907563-8339-e0c5-e025-79437f31a104/app_default_icon-0-1x_U007epad-0-1-0-sRGB-85-220-0.jpeg/512x512bb.jpg |
| kuwo | 酷我音乐 | 588673713 | https://is1-ssl.mzstatic.com/image/thumb/Purple221/v4/a8/cb/39/a8cb39c7-bc3e-c4df-188e-23f5b6943e2c/AppIcon-1x_U007emarketing-0-7-0-0-sRGB-85-220-0.png/512x512bb.jpg |
| qianqian | 千千音乐 | 468623917 | https://is1-ssl.mzstatic.com/image/thumb/Purple221/v4/00/19/14/001914e7-1072-2abd-f102-d118be91e95c/AppIcon-0-0-1x_U007emarketing-0-6-0-0-85-220.png/512x512bb.jpg |
| joox | JOOX | 914406371（HK 区） | https://is1-ssl.mzstatic.com/image/thumb/Purple211/v4/00/f8/45/00f8454d-e9c7-a52a-a896-e8c2acfa4c30/AppIcon-0-1x_U007ephone-0-1-0-sRGB-85-220-0.png/512x512bb.jpg |
| bilibili | 哔哩哔哩 | 736536022 | https://is1-ssl.mzstatic.com/image/thumb/Purple211/v4/8a/0f/7b/8a0f7b28-1dd2-3ffa-1920-bff9bbdd7bb0/AppIcon-0-0-1x_U007epad-0-1-0-sRGB-85-220.png/512x512bb.jpg |
| fivesing | 5sing音乐 | 473613148 | https://is1-ssl.mzstatic.com/image/thumb/Purple221/v4/9d/80/11/9d80113c-50c4-e5a1-38f0-b9cff815ed12/AppIcon-0-0-1x_U007emarketing-0-6-0-0-85-220.png/512x512bb.jpg |
| apple | Apple Music | 1108187390 | https://is1-ssl.mzstatic.com/image/thumb/Purple221/v4/ef/cf/1e/efcf1ef2-c20a-0363-c9eb-4f1de6bad7ec/musicValkyrie-0-0-1x_U007epad-0-1-0-85-220.png/512x512bb.jpg |

例外一项（非 App Store 原图，已标注）：

| key | 平台 | 来源 |
|---|---|---|
| jamendo | Jamendo | 官方 iOS App 已下架、App Store 无官方条目；用官网 jamendo.com 官方站点图标 android-chrome-192x192：https://www.jamendo.com/Client/assets/toolkit/images/icon/android-chrome-192x192.994137531.png |

各平台图标为其权利方商标/品牌资产，此处仅作来源标识（nominative use），
随融合版自用分发口径与 NOTICE.md 一致。

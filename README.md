<p align="center">
  <img src="docs/app-icon.png" width="112" alt="WallpaperAutoer Icon"/>
</p>

<h1 align="center">WallpaperAutoer</h1>

<p align="center">
  一款基于 <strong>.NET 8 + WPF + Direct2D / DirectComposition</strong> 打造的 Windows 多屏桌面壁纸自动轮换与管理应用。<br/>
  支持独立多屏轮播、64 种硬件加速过渡动效、本地与局域网远程图库（SMB / WebDAV）、Wallhaven 在线图库、动态壁纸及高 DPI 桌面悬浮控制条。
</p>

---

## 核心特性

### 1. 本地图库与智能管理
- **多目录统一管理**：支持同时导入多个本地壁纸文件夹、穿透子目录开关、关键词/标签实时检索、收藏筛选、方向与分辨率过滤。
- **多种浏览视图**：支持网格卡片、大图预览、文件夹分组树三种视图，支持框选批量收藏、批量移动、批量删除以及重复图片清理。
- **高清大图浏览**：内置快速大图查看器，支持自定义快捷键切图（上一张 / 下一张）、一键删除以及快速移动到指定本地文件夹。

### 2. Wallhaven 在线图库与一键入库
- **完整筛选能力**：支持关键词搜索、热门榜单/最新/随机排序、时间范围、最小分辨率、屏幕比例、分类（常规 / 动漫 / 人物）以及分级开关（SFW / Sketchy / NSFW）。
- **高效浏览与下载**：支持 API Key 与 HTTP 网络代理配置、单击一键下载（按评级自动分入 `SFW` / `Sketchy` / `NSFW` 子目录）、已浏览/已下载记录追踪以及模糊遮罩开关。

### 3. 局域网远程图库（SMB / WebDAV）
- **远程服务器管理**：支持同时配置多个 SMB 共享与 WebDAV 服务，支持目录树展开与子目录穿透。
- **流畅不卡顿**：渐进式懒加载目录与图片列表、本地缩略图/列表缓存与强制刷新、后台预加载队列、失效文件自动跳过，支持设为壁纸时自动下载到本地。

### 4. 多屏独立轮播、场景预设与悬浮控制条
- **多屏独立控制**：每个显示器独立维护播放队列、轮换倒计时、画面填充方式（Cover / Contain / Stretch）及 Contain 背景高斯模糊。
- **场景预设（Scene Preset）**：灵活绑定本地/远程文件夹、独立设置展示时长与过渡时长（0–15000 ms）、排序方式、方向过滤、定时时段启用与多屏全局快捷键切换。
- **轻量桌面悬浮窗**：支持自动 / 深色 / 浅色主题与深色玻璃卡片 / Fluent 样式，原生 Windows 11 DWM 圆角无边框呈现；实时显示来源路径、预设名称、预加载队列、文件名、分辨率与大小，并提供过渡进度、轮换倒计时与远程加载三层状态指示。

### 5. 64 种硬件加速过渡动效与动态壁纸
- **Direct2D / DirectComposition 渲染**：直接渲染至桌面 `WorkerW` 层，静止时 0% GPU/CPU 轮询占用；内置 64 种过渡效果（`tr0`–`tr63`）与 5 种缓动曲线（`Linear`、`EaseInOut`、`EaseIn`、`EaseOut`、`Bounce`），支持即时预览测试。
- **动态壁纸与系统集成**：支持视频 / GIF / HTML 动态壁纸，支持全屏应用或游戏自动暂停轮播与隐藏浮窗、开机自启、性能模式切换、配置 JSON 备份迁移以及一键移除指定显示器的 Windows 系统壁纸。

---

## 界面预览

| 本地图库 | Wallhaven 在线图库 |
| :---: | :---: |
| ![本地图库](docs/screenshots/01-local-library.png) | ![Wallhaven 在线](docs/screenshots/02-wallhaven.png) |

| 局域网远程图库（SMB / WebDAV） | 场景预设管理 |
| :---: | :---: |
| ![局域网远程](docs/screenshots/03-lan-remote.png) | ![场景预设](docs/screenshots/04-scene-presets.png) |

| 64 种过渡动效与缓动曲线 | 全局设置与快捷键 |
| :---: | :---: |
| ![过渡与动效](docs/screenshots/05-transitions.png) | ![设置](docs/screenshots/06-settings.png) |

---

## 技术栈与运行环境

- **运行环境**：Windows 10 / Windows 11（x64）
- **开发框架**：.NET 8.0 (`net8.0-windows10.0.19041.0`)、WPF、WPF-UI
- **图形渲染**：Vortice.Direct2D1 / Vortice.Direct3D11 / Vortice.DirectComposition / Vortice.DXGI
- **数据存储**：SQLite (`Microsoft.Data.Sqlite`)
- **动态内容**：Microsoft.Web.WebView2

---

## 构建与打包

### 编译运行
```powershell
dotnet build src/WallpaperAutoer.App/WallpaperAutoer.App.csproj
dotnet run --project src/WallpaperAutoer.App/WallpaperAutoer.App.csproj
```

### 一键单文件打包
项目根目录提供 `一键打包.bat`（调用 `pack.ps1`），可直接生成自包含单文件可执行程序至 `打包/` 目录（不会覆盖用户本地配置）：
```bat
一键打包.bat
```

---

## 数据与隐私说明

- 本仓库不包含任何个人账号、API Key、局域网地址或本地配置数据。
- 运行后的所有用户配置、图库索引、缩略图缓存与运行日志均保存在本机 `%LocalAppData%\WallpaperAutoer` 目录中。

---

## 打赏支持

如果这个项目对你有帮助，欢迎请作者喝杯咖啡 ☕

| 微信赞赏 | 支付宝赞赏 |
| :---: | :---: |
| <img src="docs/donate-wechat.png" width="220" alt="微信收款码"/> | <img src="docs/donate-alipay.png" width="220" alt="支付宝收款码"/> |

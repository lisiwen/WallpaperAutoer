# WallpaperAutoer

一款基于 **.NET 8 + WPF + Direct2D / DirectComposition** 打造的 Windows 多屏桌面壁纸自动轮换与管理应用，支持独立多屏轮播、64 种硬件加速过渡动效、本地与局域网远程图库（SMB / WebDAV）、Wallhaven 在线浏览与下载、动态壁纸（视频 / GIF / HTML）以及高 DPI 悬浮控制条。

---

## 核心特性

### 1. 多屏独立轮播与场景预设
- **独立多屏控制**：每个显示器独立维护播放队列、轮换倒计时、缩放裁剪模式（Cover / Contain / Stretch）及背景高斯模糊。
- **场景预设（Scene Preset）**：支持创建多个预设方案，配置轮换间隔、过渡时长（0–15000 ms）、排序方式（随机 / 文件名 / 修改时间）、横竖屏过滤（仅横屏 / 仅竖屏 / 全部）、定时自动切换预设及全局快捷键绑定。
- **独立桌面悬浮窗**：支持自动 / 深色 / 浅色主题与原生 DWM 圆角无边框外观，实时显示当前壁纸来源、文件名、分辨率/大小、预加载队列状态，以及双层进度条（过渡动画进度 + 轮换倒计时 + 远程加载进度），支持一键定位图片、快速切源、移动/删除/收藏壁纸。

### 2. 64 种硬件加速过渡动效与缓动曲线
- 基于 Direct3D 11 + Direct2D + DirectComposition 渲染到桌面 `WorkerW` 层，支持 64 种过渡效果（`tr0`–`tr63`），涵盖淡入淡出、百叶窗、网格揭示、3D 翻转/立方体、径向/星形/菱形/风车擦除、景深缩放、视差推进、水波/漩涡/故障/碎裂等特效。
- 支持 5 种缓动曲线配置：`Linear`、`EaseInOut`、`EaseIn`、`EaseOut`、`Bounce`。

### 3. 本地、局域网远程与在线图库
- **本地图库**：支持多文件夹管理、穿透子文件夹开关、网格 / 大图预览 / 文件夹分组浏览、关键词搜索、评分/方向筛选、框选批量移动与删除、高清大图浏览（支持快捷键切图/移动/删除）。
- **局域网远程图库（SMB / WebDAV）**：支持多服务器配置管理、目录树浏览与渐进式懒加载、本地缓存与强制刷新、后台预加载队列、壁纸切换失败自动跳过以及设为壁纸时自动下载到本地。
- **Wallhaven 在线图库**：支持关键词、榜单/排序、分辨率、比例、时间范围与分级筛选（SFW / Sketchy / NSFW），支持 API Key 与代理配置、单击一键下载（按评级自动分文件夹）、已浏览/已下载记录追踪及模糊遮罩开关。

### 4. 动态壁纸与系统集成
- 支持 **视频 / GIF / HTML** 动态壁纸（基于 WebView2 / 帧调度），可按显示器独立启用或退出。
- 支持开机自启、性能模式切换（省电 / 均衡 / 高刷）、全局快捷键控制以及一键清除指定显示器的 Windows 系统壁纸。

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

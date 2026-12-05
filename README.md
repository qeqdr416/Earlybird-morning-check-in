# EarlyBird · 早自习打卡桌面版（v1.1）

> 学生早自习打卡系统 —— 由单文件打卡网页封装的 **Windows 桌面应用**。  
> 双击确认防误触、早鸟 / 准时 / 迟到自动判定、记录本地永久保存，内置排行榜、个人月历、统计看板与完整数据备份。

EarlyBird 将前端打卡页面（`wwwroot/index.html`）封装为原生 Windows 桌面程序：网页层负责全部交互界面与打卡逻辑，WPF 外壳负责窗口拖动 / 缩放 / 最大化、本地目录持久化、导出目录接管、外部链接跳转与定时开机自启等系统能力。

---

## ✨ 功能特性

### 核心打卡与统计
- **双击防误触打卡**：首次点击进入 2 秒确认预备态，再次点击才按当前系统时间记录并判档，避免误触。
- **自动时间窗判定**：按早自习时间窗（开放 `05:00` / 早鸟截止 `06:38` 前 / 准时截止 `06:46` 前 / 关闭 `07:30`）自动判定「早鸟（Early bird）／准时（On time）／迟到（Late）」，并实时显示早鸟余量与倒计时。
- **排行榜与个人打卡日历**：支持按全部时间、本月、本周、上周、当前周期或自定义日期区间排名；点击任意同学或记录行可弹出 **个人月度打卡日历**，以金（早鸟）/ 绿（准时）/ 红（迟到）色块直观展示每日出勤情况。
- **Records 记录管理与数据看板**：
  - 支持按姓名/日期搜索、按状态筛选，并可在「按日期分组」与「紧凑表格」两种视图间切换；
  - 内置状态构成环形图、近 14 天趋势柱状图与打卡时刻分布图，全部使用手绘 SVG 实现，支持一键导出 PNG 图片。
- **名单与自定义头像**：
  - 支持手动新增/删除名单、批量导入名单、为每位同学单独或按文件名批量导入头像（内嵌本地数据，不依赖原图）；
  - 设置页可随时切换「显示头像」，关闭后统一回退显示默认姓氏头像。
- **高危操作长按确认**：清除图标、清除记录、合并导入备份等关键操作接入 `HoldButton` 长按确认弹窗，有效防止误操作。

### 个性化与桌面外壳能力
- **自定义静态背景与半透明打卡卡片**：
  - 支持在设置页导入本地图片作为静态背景（自动压缩适配并独立保存），也可保持不导入、随时一键清除恢复默认背景；
  - 学生打卡页面卡片空白区域呈半透明玻璃质感，头像、姓名、时间徽章与操作按钮保持 100% 不透明，兼顾美观与可读性。
- **定时开机自启（`05:00–07:30`）**：开启后写入当前用户注册表 `Run` 键（附带 `--autostart`）；仅当开机或登录时的系统时间处于 `05:00` 至 `07:30` 才会自动启动，其余时段开机静默跳过（手动双击打开不受时段限制）。
- **明暗双主题与界面偏好**：支持浅色 / 深色主题切换、显示秒数开关、打卡与交互提示音开关、性能模式开关，偏好均可随备份文件同步导出与还原。
- **版本系统与内置更新日志**：顶栏及「About（关于）」页面展示当前版本号（`v1.1`）、运行环境与完整更新日志，见 [CHANGELOG.md](./CHANGELOG.md)。
- **原生桌面窗口体验**：无边框圆角窗口（Win11 原生圆角与状态描边）、Win32 原生顶栏拖动与八向边缘缩放（兼容 Win10/Win11 及高 DPI）、最大化自动避让任务栏、拖出屏幕自动夹回工作区。
- **数据可携带**：支持导出详细/排行榜 CSV（兼容 Excel / WPS UTF-8 与 GBK/UTF-16 多编码导入）及完整 JSON 备份（含名单、记录、头像与设置偏好），可在设置页自定义导出文件夹。

---

## 🧱 技术栈

| 层 | 技术 |
| --- | --- |
| 桌面外壳 | .NET 8（`net8.0-windows`）、WPF、C# 12 |
| 网页渲染 | Microsoft Edge WebView2 `1.0.2651.64` |
| 图标提取 | `System.Drawing.Common 6.0.0` |
| 前端界面 | 单文件 HTML + CSS + JavaScript（内嵌字体与音效资源，离线可用） |
| 目标平台 | Windows x64 |

---

## 📁 目录结构

```text
Earlybird-morning-check-in/
├── CHANGELOG.md                        # 版本更新日志（v1.0 → v1.1）
├── global.json                         # 锁定 .NET SDK 版本（8.0.404，rollForward latestFeature）
├── LICENSE                             # MIT 开源许可
├── README.md
├── .gitignore
├── .gitattributes
└── src/
    └── EarlyBird.App/
        ├── EarlyBird.App.csproj        # 项目配置：依赖、版本（1.1）、自包含发布与嵌入资源
        ├── app.manifest                # 应用清单（DPI 感知与系统兼容性）
        ├── Assets/
        │   └── earlybird.ico           # 应用图标（窗口 / 任务栏 / Alt-Tab 同源）
        ├── App.xaml / App.xaml.cs      # 应用入口、--autostart 时段校验与全局异常落盘
        ├── MainWindow.xaml / .cs       # 主窗口（WebView2 宿主、Win32 原生拖动缩放、导出与注册表桥接）
        ├── Shell/
        │   ├── Native.cs               # Win32 / DWM 互操作（WM_NCLBUTTONDOWN、工作区约束、Win11 圆角描边）
        │   ├── Paths.cs                # 数据根解析（优先 exe 旁 UserData\，不可写时回退 %LOCALAPPDATA%）
        │   ├── ShellState.cs           # 外壳状态持久化（shell.json）
        │   ├── ShellAssets.cs          # 嵌入资源读取（inject.css / inject.js）
        │   ├── inject.css              # 外壳注入样式（窗口控制按钮与边缘缩放热区）
        │   └── inject.js               # 外壳注入脚本（窗口交互与宿主桥接）
        └── wwwroot/
            └── index.html              # 应用前端本体（全部打卡业务与离线界面）
```

---

## 🚀 快速开始

### 环境要求

- **Windows 10 / Windows 11（x64）**
- **.NET SDK 8.0**（仓库内 `global.json` 已锁定 `8.0.404`，`rollForward: latestFeature`）
- **Microsoft Edge WebView2 运行时**：Windows 11 及新版 Windows 10 通常已内置；从源码调试或目标机器为精简版/旧版 Windows 10 且未预装时，安装一次官方常青版 WebView2 Runtime 即可运行。

### 构建

```powershell
dotnet build src/EarlyBird.App/EarlyBird.App.csproj -c Release
```

### 运行（调试）

```powershell
dotnet run --project src/EarlyBird.App/EarlyBird.App.csproj -c Release
```

### 发布打包（自包含 .NET 运行时，解压即用）

```powershell
dotnet publish src/EarlyBird.App/EarlyBird.App.csproj `
    -c Release -r win-x64 --self-contained -p:PublishSingleFile=false
```

发布成品位于 `src/EarlyBird.App/bin/Release/net8.0-windows/win-x64/publish/`（已内置 `.NET 8` 运行时，目标机无需额外安装 .NET）。对外分发打包前请留意排除或清理该目录下的本机测试 `UserData\` 文件夹。

---

## 💾 数据与存储

- **数据根目录**：优先使用程序所在文件夹旁的 `UserData\`，实现「数据随程序迁移」——整夹复制即可备份迁移，删除 `UserData\` 即恢复初始状态。
- 若程序放在只读目录（如 `Program Files`），将自动回退到 `%LOCALAPPDATA%\EarlyBird`（首次迁移时自动拷贝旧数据）。
- **业务数据**：打卡记录、名单、内嵌头像与开关偏好保存在 WebView2 的 `localStorage` 中；自定义的静态背景图片存放在独立 `localStorage` 键中，互不挤占额度。
- **外壳状态**：窗口位置、尺寸、最大化状态与主题保存在数据根下的 `shell.json`。
- **错误日志**：未捕获异常写入数据根下的 `error.log`，便于问题排查。

---

## 🔒 隐私与致谢

- **纯本地离线运行**：所有打卡数据与设置仅保存在本机，不上传任何服务器；仓库内已通过 `.gitignore` 排除测试 CSV、`UserData\` 与本地构建产物。
- **开源致谢**：
  - 界面交互与动效组件改造自 [uiverse-io/galaxy](https://github.com/uiverse-io/galaxy)（MIT）与 React Bits `HoldButton` 组件；
  - 图标与统计图表为自绘 SVG，英文字体 **Plus Jakarta Sans**（SIL Open Font License 1.1）已内嵌离线使用。

---

## 🤝 参与贡献

欢迎通过 Issue / Pull Request 参与改进：

1. Fork 本仓库并新建功能分支；
2. 保持前端页面（`wwwroot/index.html`）与 WPF 外壳（`MainWindow.xaml.cs` / `Shell/`）的职责边界清晰；
3. 提交 PR 并附上改动说明与验证方式。

---

## 📄 许可

本项目基于 **MIT License** 开源，详情见 [LICENSE](./LICENSE)。

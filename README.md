# EarlyBird · 早自习打卡桌面版

> 学生早自习打卡系统 —— 由 `morning-checkin.html` 包装的 **Windows 桌面外壳**。
> 早鸟 / 准时 / 迟到自动判定，记录永久保存，自带排行榜与数据导出。

EarlyBird 把一个单文件打卡网页（`wwwroot/index.html`）包装成原生 Windows 桌面应用：
网页负责全部界面与打卡逻辑，WPF 外壳负责网页自身做不到的事——窗口拖拽 / 缩放 / 最大化、
文件落盘、外部链接、开机自启，以及把网页的提示条接到宿主事件上。

---

## ✨ 功能特性

- **自动判定**：按档位时间窗（早自习 06:38 / 06:46）自动把每次打卡判为
  「早鸟（Early bird）／准时（On time）／迟到（Late）」，并给出早鸟余量。
- **记录永久保存**：打卡数据存于本地，长期保留，不依赖联网。
- **排行榜**：内置按早鸟次数 / 准时率等维度的排行。
- **数据导出**：一键导出打卡记录（CSV）。
- **桌面外壳能力**：
  - 无边框圆角窗口，Win11 下圆角 / 1px 描边随主题、激活态、最大化状态统一切换；
  - 窗口拖拽 / 缩放，最大化自动避开任务栏，拖出屏幕自动夹回工作区；
  - 窗口位置 / 尺寸 / 主题记忆，跨显示器安全还原；
  - 外部链接用系统浏览器打开，文件导出走系统下载文件夹或自定义目录；
  - 开机自启（注册表 `Run` 键），可一键开关；
  - 明暗双主题，跟随网页配色。

## 🧱 技术栈

| 层 | 技术 |
| --- | --- |
| 外壳 | .NET 8（`net8.0-windows`）、WPF、C# 12 |
| 网页渲染 | Microsoft WebView2 `1.0.2651.64` |
| 图标提取 | `System.Drawing.Common 6.0.0` |
| 网页本体 | 单文件 HTML + CSS + JS（字体已 base64 内嵌，离线可用） |
| 目标平台 | Windows x64 |

## 📁 目录结构

```
earlybird/
├── global.json                     # 锁定 .NET SDK 版本（8.0.404，rollForward latestFeature）
├── LICENSE                        # MIT 许可
├── README.md
├── .gitignore
├── .gitattributes
└── src/
    └── EarlyBird.App/
        ├── EarlyBird.App.csproj   # 项目文件：依赖、发布、嵌入资源
        ├── app.manifest            # 应用清单（DPI、兼容性）
        ├── Assets/
        │   └── earlybird.ico       # 应用图标（窗口/任务栏/Alt-Tab 同源）
        ├── App.xaml / App.xaml.cs  # 应用入口、全局异常落盘
        ├── MainWindow.xaml / .cs   # 桌面外壳主窗口（窗口、WebView2、宿主桥接）
        ├── Shell/
        │   ├── Native.cs           # Win32 / DWM：最大化钉工作区、圆角、边框色、夹回屏幕
        │   ├── Paths.cs            # 数据根解析：exe 旁 UserData\，不可写回退 %LOCALAPPDATA%
        │   ├── ShellState.cs       # 外壳持久化：窗口位置/尺寸/最大化/主题（shell.json）
        │   ├── ShellAssets.cs      # 嵌入资源读取（inject.css / inject.js）
        │   ├── inject.css          # 注入网页的外壳样式
        │   └── inject.js           # 注入网页的外壳脚本（提示条 ↔ 宿主事件）
        └── wwwroot/
            └── index.html          # 打卡网页本体（界面 + 逻辑，离线可用）
```

## 🚀 快速开始

### 环境要求

- **Windows x64**
- **.NET SDK 8.0**（仓库内 `global.json` 已锁定 `8.0.404`，`rollForward: latestFeature`）

> WebView2 运行时：发布版为自包含打包，会自带运行时，目标机无需额外安装；
> 从源码直接 `dotnet run` 时需本机已安装 WebView2 运行时。

### 构建

```powershell
dotnet build src/EarlyBird.App/EarlyBird.App.csproj -c Release
```

### 运行（调试）

```powershell
dotnet run --project src/EarlyBird.App/EarlyBird.App.csproj -c Release
```

### 发布打包（自包含，解压即用）

```powershell
dotnet publish src/EarlyBird.App/EarlyBird.App.csproj `
    -c Release -r win-x64 --self-contained -p:PublishSingleFile=false
```

发布产物位于 `src/EarlyBird.App/bin/Release/net8.0-windows/win-x64/`，
整个文件夹拷到任意 Windows 机器即可运行，目标机**无需安装任何运行库**。

## 💾 数据与存储

- **数据根**：优先使用发行版文件夹内 `UserData\`（exe 旁），数据跟着程序走——
  整个发布文件夹拷走即完成备份与迁移，删掉 `UserData\` 即恢复出厂。
- 若 exe 旁不可写（如放进 `Program Files` / 只读盘），自动回退到
  `%LOCALAPPDATA%\EarlyBird`；首次在新位置运行时会把旧目录整体搬过来。
- **打卡数据**：存于 WebView2 的 `localStorage`（位于数据根内）。
- **外壳状态**：窗口位置 / 尺寸 / 主题存于数据根下的 `shell.json`。
- **错误日志**：全局异常写入数据根下的 `error.log`，便于用户回传排查。

## 🔒 隐私说明

- 本应用**纯本地运行**，打卡数据与状态均保存在本机，不上传任何服务器。
- 仓库内**不包含**任何真实打卡记录、测试数据或本机运行时数据；
  含个人信息的测试 CSV、`UserData\` 运行时档案等均已通过 `.gitignore` 排除，
  不会随源码公开。

## 🤝 贡献

欢迎通过 Issue / Pull Request 参与：

1. Fork 并新建分支；
2. 提交改动（保持 `wwwroot/index.html` 与外壳的职责划分：界面逻辑在网页，宿主能力在外壳）；
3. 发起 PR 并描述动机与验证方式。

## 📄 许可

本项目基于 **MIT License** 开源，见 [LICENSE](./LICENSE)。

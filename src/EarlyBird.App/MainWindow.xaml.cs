using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace EarlyBird.App;

/// <summary>
/// 桌面外壳主窗口。
///
/// 分工：网页（wwwroot/index.html，与 morning-checkin.html 逐字一致）负责全部界面；
/// 本窗口负责网页自身做不到的事 —— 窗口拖动/缩放/最大化、文件落盘、外部链接、
/// 开机自启注册表，以及把网页的提示条接到宿主事件上。
/// </summary>
public partial class MainWindow : Window
{
    private const string VirtualHost = "earlybird.local";
    private const string StartUrl = "https://earlybird.local/index.html";
    private const string LsKey = "morning-checkin:v1";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "EarlyBird";
    private const string WebView2RuntimeUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    private readonly ShellState _state = ShellState.Load();
    private readonly string _shellDir = Paths.ShellDir;   // 数据根：优先 exe 旁 UserData\（见 Shell/Paths.cs）

    private bool _booted;
    private bool _resizing;
    private bool _nativeNC;     // WebView2 原生非客户区支持是否已开启（决定拖动走哪条链路）
    private bool _stateSaved;
    private bool? _lastFrameRounded;
    private int? _lastFrameBorder = -1;
    private string _resizeEdge = string.Empty;
    private double _dpr = 1.0;
    private string _theme = "light";
    private string? _exportDir;   // 导出文件夹（读自网页 settings.exportDir；空 = 系统下载文件夹）

    // 一次缩放会话的起始基准
    private double _rsCursorX, _rsCursorY;
    private double _rsLeft, _rsTop, _rsW, _rsH;

    public MainWindow()
    {
        InitializeComponent();

        // 窗口/任务栏/Alt-Tab 图标直接从 exe 自身提取：与资源管理器里看到的
        // exe 文件图标永远同源（以后换图标只改 Assets\earlybird.ico 一处即可）；
        // XAML 里的 Icon="Assets/earlybird.ico" 仅作提取失败时的兜底。
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (ico is not null)
                {
                    Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle, System.Windows.Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                }
            }
        }
        catch { /* 提取失败沿用 XAML 资源图标，不影响启动 */ }

        _theme = _state.Theme;
        Background = PageBrush(_theme);
        View.DefaultBackgroundColor = PageColor(_theme);

        _state.ApplyTo(this);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += (_, _) => { PostWindowState(); UpdateFrame(); };
        Activated += (_, _) => UpdateFrame();
        Deactivated += (_, _) => UpdateFrame();
        Closing += (_, _) => { if (!_stateSaved) SaveState(); };
    }

    private static string WwwRoot => Path.Combine(AppContext.BaseDirectory, "wwwroot");

    private double DpiScale
    {
        get
        {
            try { return VisualTreeHelper.GetDpi(this).DpiScaleX; }
            catch { return 1.0; }
        }
    }

    /* ==========================================================================
       窗口外壳
       ========================================================================== */

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        UpdateFrame();

        if (_state.Maximized) WindowState = WindowState.Maximized;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_GETMINMAXINFO)
        {
            // WindowStyle=None 的窗口默认会最大化到整块屏幕（盖住任务栏），这里钉回工作区
            var dpi = DpiScale;
            Native.ClampMaximizedSize(hwnd, lParam,
                (int)Math.Ceiling(MinWidth * dpi),
                (int)Math.Ceiling(MinHeight * dpi));
            handled = true;
        }
        else if (msg == Native.WM_EXITSIZEMOVE)
        {
            // 系统移动/缩放循环（原生标题栏拖动、DragMove、系统缩放）刚结束：
            // 把窗口夹回最近显示器的工作区，保证不会被整个拖出可视区域
            ClampToDesktop(hwnd);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 圆角 / 描边随状态统一切换：
    ///   常态   —— 圆角 + 主题色 1px 描边（失活时描边变淡一档，窗口"退后"半步）；
    ///   最大化 —— 直角 + 无描边（圆角顶在屏幕边缘、描边围着屏幕一圈都很难看）。
    /// </summary>
    private void UpdateFrame()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            bool rounded = WindowState != WindowState.Maximized;
            int? border = !rounded
                ? null
                : IsActive
                    ? (_theme == "dark" ? 0x262C36 : 0xE2E6EC)
                    : (_theme == "dark" ? 0x1B2129 : 0xD6DBE3);

            if (_lastFrameRounded != rounded)
            {
                _lastFrameRounded = rounded;
                Native.SetRounded(hwnd, rounded);
            }
            if (_lastFrameBorder != border)
            {
                _lastFrameBorder = border;
                Native.SetBorder(hwnd, border);
            }
        }
        catch { }
    }

    /// <summary>
    /// 系统拖动结束后保证窗口仍可达：至少露出 150×64 设备像素与工作区相交
    /// （标题栏永远够得着），超出就整段平移回来，不改变窗口大小。
    /// </summary>
    private void ClampToDesktop(IntPtr hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var r)) return;
        var mi = Native.MonitorInfoOfWindow(hwnd);
        if (mi is null) return;
        var work = mi.Value.rcWork;

        var dpi = DpiScale;
        var needW = (int)(150 * dpi);
        var needH = (int)(64 * dpi);
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;

        int x = r.Left, y = r.Top;
        if (r.Right < work.Left + needW) x = work.Left + needW - w;
        if (r.Left > work.Right - needW) x = work.Right - needW;
        if (r.Bottom < work.Top + needH) y = work.Top + needH - h;
        if (r.Top > work.Bottom - needH) y = work.Bottom - needH;

        if (x != r.Left || y != r.Top)
        {
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
    }

    private static SolidColorBrush PageBrush(string theme) => theme == "dark"
        ? new SolidColorBrush(Color.FromRgb(0x0D, 0x11, 0x17))
        : new SolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF7));

    private static System.Drawing.Color PageColor(string theme) => theme == "dark"
        ? System.Drawing.Color.FromArgb(0x0D, 0x11, 0x17)
        : System.Drawing.Color.FromArgb(0xF4, 0xF5, 0xF7);

    private void SaveState()
    {
        _state.CaptureFrom(this);
        _state.Theme = _theme;
        _state.Save();
    }

    /* ==========================================================================
       WebView2 启动
       ========================================================================== */

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_booted) return;
        _booted = true;
        await BootAsync();
    }

    private async Task BootAsync()
    {
        if (!Directory.Exists(WwwRoot))
        {
            ShowFallback(new DirectoryNotFoundException("找不到网页目录：" + WwwRoot));
            return;
        }

        try
        {
            // userDataFolder 必须显式指定且固定：localStorage（打卡数据）就存在这里面。
            // 位置由 Paths 决定 —— 优先发行版文件夹（数据跟程序走），只读环境退回 %LOCALAPPDATA%。
            var opts = new CoreWebView2EnvironmentOptions();
            opts.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_shellDir, "WebView2"), opts);
            await View.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            ShowFallback(ex);
            return;
        }

        var core = View.CoreWebView2;
        if (core is null)
        {
            ShowFallback(new InvalidOperationException("CoreWebView2 未能初始化。"));
            return;
        }

        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;   // 桌面应用不弹「重新加载 / 另存为 / 检查」
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreDevToolsEnabled = true;               // F12 仍可排查问题
        s.AreBrowserAcceleratorKeysEnabled = true;
        s.IsSwipeNavigationEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        try { s.IsPinchZoomEnabled = false; } catch { }

        // 禁用 WebView2 原生非客户区支持：页面存在 html { zoom: 1.15 } 与 sticky 顶栏时，
        // Chromium 同步给 WM_NCHITTEST 的 no-drag 挖空区域会偶发错位覆盖 .win-ctl 按钮，
        // 导致右上角 3 个窗口控制按钮被系统当成 HTCAPTION 吞掉点击（表现为延迟或点不动）。
        // 全部保持 HTCLIENT + 纯客户端拖动（WPF DragMove）即可 100% 消除吞点击问题。
        try { s.IsNonClientRegionSupportEnabled = false; } catch { }
        _nativeNC = false;

        core.WebMessageReceived += OnWebMessage;
        core.DownloadStarting += OnDownloadStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += OnProcessFailed;

        try
        {
            // 用虚拟主机而不是 file:// ：页面因此处于安全上下文（https），
            // localStorage / clipboard / MutationObserver 等行为与浏览器里完全一致。
            core.SetVirtualHostNameToFolderMapping(VirtualHost, WwwRoot,
                CoreWebView2HostResourceAccessKind.Allow);
        }
        catch (Exception ex)
        {
            ShowFallback(ex);
            return;
        }

        try
        {
            // 把「原生非客户区是否可用」作为开关先写进页面，再跑外壳脚本：
            // inject.js 据此决定走原生路径（app-region）还是 postMessage 兜底。
            var bootFlag = "window.__ebNativeNC=" + (_nativeNC ? "true" : "false") + ";";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(bootFlag + ShellAssets.DocumentStartScript);
        }
        catch { /* 注入失败不影响打卡，只是少了窗口按钮 */ }

        core.Navigate(StartUrl);
    }

    /* ==========================================================================
       网页 → 宿主
       ========================================================================== */

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(e.WebMessageAsJson); }
        catch { return; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            switch (Str(root, "type"))
            {
                case "ready":
                    _dpr = Num(root, "dpr", 1.0);
                    var t = Str(root, "theme");
                    if (!string.IsNullOrEmpty(t)) { _theme = t!; UpdateFrame(); }
                    PostWindowState();
                    ReadStoredSettings();
                    break;

                case "theme":
                    var tt = Str(root, "theme");
                    if (!string.IsNullOrEmpty(tt)) { _theme = tt!; UpdateFrame(); }
                    break;

                case "window":
                    var act = Str(root, "action");
                    Dispatcher.BeginInvoke(new Action(() => HandleWindowAction(act)), DispatcherPriority.Send);
                    break;

                case "toggleMaximize":
                    Dispatcher.BeginInvoke(new Action(ToggleMaximize), DispatcherPriority.Send);
                    break;

                case "dragStart":
                    BeginDrag();
                    break;

                case "systemMenu":
                    ShowSystemMenu(Num(root, "x", 0), Num(root, "y", 0));
                    break;

                case "resizeStart":
                    BeginResize(root);
                    break;

                case "resizeMove":
                    ContinueResize(root);
                    break;

                case "resizeEnd":
                    EndResize();
                    break;

                case "storage":
                    if (Str(root, "key") == LsKey)
                    {
                        var value = Str(root, "value");
                        if (!string.IsNullOrEmpty(value)) ApplyStoredSettings(value!);
                    }
                    break;

                case "pickDir":
                    PickExportDir();
                    break;
            }
        }
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double Num(JsonElement obj, string name, double fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? d : fallback;

    /* ---------------- 窗口动作 ---------------- */

    private void HandleWindowAction(string? action)
    {
        switch (action)
        {
            case "minimize":
                WindowState = WindowState.Minimized;
                break;
            case "close":
                SaveState();
                _stateSaved = true;
                Hide();
                Close();
                break;
            case "maximize":
            case "toggleMaximize":
                ToggleMaximize();
                break;
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void PostWindowState()
    {
        var core = View.CoreWebView2;
        if (core is null) return;
        try
        {
            core.PostWebMessageAsJson("{\"type\":\"winstate\",\"maximized\":" +
                                      (WindowState == WindowState.Maximized ? "true" : "false") + "}");
        }
        catch { }
    }

    /// <summary>
    /// 【兜底链路】老 WebView2 没有原生非客户区支持时才走：页面 pointerdown → postMessage →
    /// 系统模态移动循环（DragMove）。原生支持开启时页面根本收不到顶栏的 pointer 事件，
    /// 拖动已由系统直接处理（见 BootAsync 里的 IsNonClientRegionSupportEnabled）。
    /// </summary>
    private void BeginDrag()
    {
        if (_nativeNC) return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (Mouse.LeftButton != MouseButtonState.Pressed) return;
                if (WindowState == WindowState.Maximized) RestoreUnderCursor();
                DragMove();
            }
            catch { /* 鼠标已经抬起等边缘情况，忽略 */ }
        }), DispatcherPriority.Send);
    }

    /// <summary>【兜底链路】最大化状态下拖动 → 先还原，并让光标仍落在窗口的同一横向比例上（贴合系统手感）。</summary>
    private void RestoreUnderCursor()
    {
        if (!Native.GetCursorPos(out var pt)) { WindowState = WindowState.Normal; return; }

        var dpi = DpiScale;
        var cx = pt.X / dpi;
        var cy = pt.Y / dpi;

        var ratio = ActualWidth > 1 ? (cx - Left) / ActualWidth : 0.5;
        ratio = Math.Clamp(ratio, 0.06, 0.94);

        WindowState = WindowState.Normal;
        Left = cx - ratio * Width;
        Top = cy - 24;
    }

    private void ShowSystemMenu(double screenX, double screenY)
    {
        if (_nativeNC) return;   // 原生路径下系统菜单由 DefWindowProc 直接弹出

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { SystemCommands.ShowSystemMenu(this, new Point(screenX, screenY)); }
            catch { }
        }), DispatcherPriority.Send);
    }

    /* ---------------- 缩放会话 ----------------
       全窗口 WebView2 会挡住宿主自己的缩放边框（WebView2Feedback #4538），
       所以由页面把边缘命中与位移报上来，这里换算成窗口矩形。

       性能关键：一帧只做一次 SetWindowPos（设备像素、x/y/cx/cy 一次带齐）。
       旧实现分别给 Left/Top/Width/Height 赋值 —— 每个依赖属性 setter 内部
       各自触发一次 SetWindowPos，一帧最多 4 次原生窗口操作，是缩放卡顿的主因。
       丢失 mouseup 的兜底改在页面侧用 ev.buttons 判断（见 inject.js），
       宿主不再轮询 GetAsyncKeyState（合成事件下读不到，会误判中断）。 */

    private void BeginResize(JsonElement msg)
    {
        var edge = Str(msg, "edge");
        if (string.IsNullOrEmpty(edge)) return;

        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            UpdateLayout();
        }

        _resizeEdge = edge!;
        _rsCursorX = Num(msg, "x", 0);
        _rsCursorY = Num(msg, "y", 0);
        _rsLeft = Left;
        _rsTop = Top;
        _rsW = Width;
        _rsH = Height;
        _resizing = true;
    }

    private void ContinueResize(JsonElement msg)
    {
        if (!_resizing) return;

        // 页面报的是屏幕 CSS px，窗口用的是 DIP —— 两边的缩放比不一定相同（高 DPI 屏）
        var k = _dpr > 0 ? DpiScale / _dpr : 1.0;
        var dx = (Num(msg, "x", _rsCursorX) - _rsCursorX) * k;
        var dy = (Num(msg, "y", _rsCursorY) - _rsCursorY) * k;

        double left = _rsLeft, top = _rsTop, w = _rsW, h = _rsH;
        var e = _resizeEdge;
        var wa = SystemParameters.WorkArea;   // 最大尺寸 = 工作区：不允许拉得比屏幕还大

        if (e.Contains('e')) w = Math.Max(MinWidth, Math.Min(wa.Width, _rsW + dx));
        if (e.Contains('s')) h = Math.Max(MinHeight, Math.Min(wa.Height, _rsH + dy));
        if (e.Contains('w')) { w = Math.Max(MinWidth, Math.Min(wa.Width, _rsW - dx)); left = _rsLeft + (_rsW - w); }
        if (e.Contains('n')) { h = Math.Max(MinHeight, Math.Min(wa.Height, _rsH - dy)); top = _rsTop + (_rsH - h); }

        // 一次 SetWindowPos 带齐位置与尺寸（设备像素）；WPF 的 Left/Top/Width/Height
        // 会在 WM_WINDOWPOSCHANGED 里自动同步，缩放会话结束后的 SaveState 读到的就是最终值
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dpi = DpiScale;
        Native.SetWindowPos(hwnd, IntPtr.Zero,
            (int)Math.Round(left * dpi), (int)Math.Round(top * dpi),
            (int)Math.Round(w * dpi), (int)Math.Round(h * dpi),
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void EndResize()
    {
        if (!_resizing) return;
        _resizing = false;
        SaveState();
    }

    /* ==========================================================================
       导航 / 下载
       ========================================================================== */

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsExternal(e.Uri)) return;
        e.Cancel = true;
        OpenExternal(e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // 关于页里那个 target="_blank" 的 GitHub 链接 → 交给系统默认浏览器
        e.Handled = true;
        OpenExternal(e.Uri);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        PostWindowState();
        SeedSampleIfPresent();
        ReadStoredSettings();
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.BrowserProcessExited) return;
        Dispatcher.BeginInvoke(new Action(() =>
            ShowFallback(new InvalidOperationException("WebView2 的浏览器进程已退出。"))));
    }

    private static bool IsExternal(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        return !string.Equals(u.Host, VirtualHost, StringComparison.OrdinalIgnoreCase);
    }

    private static void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }

    /// <summary>
    /// 网页导出 CSV / JSON / PNG 用的是 a[download] + blob，宿主接管后直接落盘，
    /// 不再弹 WebView2 自带的下载浮层 —— 与网页「导出即完成、用提示条反馈」的语感一致。
    /// 保存目录：设置页选了「导出文件夹」且目录存在时用它，否则用系统下载文件夹。
    /// </summary>
    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true;
        try
        {
            var suggested = Path.GetFileName(e.ResultFilePath);
            if (string.IsNullOrWhiteSpace(suggested)) suggested = "earlybird-export";

            var dir = !string.IsNullOrWhiteSpace(_exportDir) && Directory.Exists(_exportDir)
                ? _exportDir!
                : DownloadsDir();
            var target = UniquePath(Path.Combine(dir, suggested));
            e.ResultFilePath = target;

            var op = e.DownloadOperation;
            var reported = false;
            op.StateChanged += (_, _) =>
            {
                if (reported) return;
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    reported = true;
                    InPageToast("info", "已导出到 " + target);
                }
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                {
                    reported = true;
                    InPageToast("late", "导出失败：" + op.InterruptReason);
                }
            };
        }
        catch (Exception ex)
        {
            InPageToast("late", "导出失败：" + ex.Message);
        }
    }

    private void InPageToast(string kind, string text)
    {
        var core = View.CoreWebView2;
        if (core is null) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "toast", kind, text })); }
        catch { }
    }

    private static string DownloadsDir()
    {
        try
        {
            // 走注册表里的「已知文件夹」，这样被 OneDrive 重定向过的下载目录也能正确定位
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders");
            if (key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string dir && Directory.Exists(dir))
                return dir;
        }
        catch { }

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(fallback)
            ? fallback
            : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{name} ({Guid.NewGuid():N}){ext}");
    }

    /* ==========================================================================
       偏好同步：网页设置 → 桌面外壳
       「开机自启」开关 → 真正的 HKCU Run 项（网页无权写注册表，由外壳落地）；
       「导出文件夹」→ 缓存到 _exportDir，接管下载时作为保存目录。
       ========================================================================== */

    /// <summary>
    /// 一次性示例数据播种：UserData\sample-checkin-data.json 存在时灌入 localStorage。
    /// 页面侧 __ebApplySeed 保留当前偏好（settings）与非空 avatars（图标按姓名），只替换名单/记录并自刷新；
    /// 现有数据非空时先备份到 UserData\db-backup-*.json，随时可从 Data 页导回；
    /// 播完改名 .done 保证只播一次 —— 想重新播种，把 .done 改回 .json 再启动即可。
    /// </summary>
    private async void SeedSampleIfPresent()
    {
        try
        {
            var core = View.CoreWebView2;
            if (core is null) return;
            var seedPath = Path.Combine(Paths.ShellDir, "sample-checkin-data.json");
            if (!File.Exists(seedPath)) return;

            var seedJson = File.ReadAllText(seedPath);

            // 现有数据先备份（空库不备）
            try
            {
                var raw = await core.ExecuteScriptAsync(
                    "localStorage.getItem(" + JsonSerializer.Serialize(LsKey) + ")");
                var cur = JsonSerializer.Deserialize<string>(raw);
                if (!string.IsNullOrEmpty(cur))
                {
                    var bak = Path.Combine(Paths.ShellDir,
                        "db-backup-before-sample-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                    File.WriteAllText(bak, cur!);
                }
            }
            catch { }

            // 注入种子（页面侧写 localStorage 并自动刷新）；无论成败都改名，避免每次启动重复播
            await core.ExecuteScriptAsync(
                "window.__ebApplySeed&&window.__ebApplySeed(" + JsonSerializer.Serialize(seedJson) + ")");
            try { File.Move(seedPath, seedPath + ".done", overwrite: true); } catch { }
        }
        catch { /* 播种失败不拦启动，照常进入程序 */ }
    }

    private async void ReadStoredSettings()
    {
        try
        {
            var core = View.CoreWebView2;
            if (core is null) return;
            var raw = await core.ExecuteScriptAsync(
                "localStorage.getItem(" + JsonSerializer.Serialize(LsKey) + ")");
            var json = JsonSerializer.Deserialize<string>(raw);
            if (!string.IsNullOrEmpty(json)) ApplyStoredSettings(json!);
        }
        catch { }
    }

    private void ApplyStoredSettings(string dbJson)
    {
        bool? autoStart = null;
        string? exportDir = null;
        try
        {
            using var doc = JsonDocument.Parse(dbJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("settings", out var settings)) return;
            if (settings.ValueKind != JsonValueKind.Object) return;

            if (settings.TryGetProperty("autoStart", out var flag)
                && (flag.ValueKind == JsonValueKind.True || flag.ValueKind == JsonValueKind.False))
                autoStart = flag.GetBoolean();

            if (settings.TryGetProperty("exportDir", out var dir)
                && dir.ValueKind == JsonValueKind.String)
                exportDir = dir.GetString();
        }
        catch { return; }

        if (autoStart.HasValue) ApplyAutoStart(autoStart.Value);
        _exportDir = string.IsNullOrWhiteSpace(exportDir) ? null : exportDir;
    }

    /// <summary>把「开机自启」开关落到 HKCU Run 键；每次都重写，程序搬家也能自愈。</summary>
    private void ApplyAutoStart(bool autoStart)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (autoStart)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                // 每次启动都重写一遍：程序被移动过目录也能自愈
                key.SetValue(RunValueName, "\"" + exe + "\"", Microsoft.Win32.RegistryValueKind.String);
            }
            else if (key.GetValue(RunValueName) is not null)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch { /* 组策略 / 权限受限时静默失败，不影响打卡本身 */ }
    }

    /// <summary>
    /// 设置页「导出文件夹」：弹系统对话框选目录（用 WPF 自带 OpenFileDialog 的选文件夹惯用法，
    /// 不引入 WinForms 依赖），结果经 pickDirResult 消息回给页面落进 settings.exportDir。
    /// </summary>
    private void PickExportDir()
    {
        string? picked = null;
        try
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择导出文件夹",
                ValidateNames = false,      // 允许「文件夹 + 占位文件名」的组合
                CheckFileExists = false,
                CheckPathExists = true,
                FileName = "选择此文件夹",   // 打开时进入该目录，取其目录名
            };
            if (!string.IsNullOrWhiteSpace(_exportDir) && Directory.Exists(_exportDir))
                dlg.InitialDirectory = _exportDir;

            if (dlg.ShowDialog(this) == true)
            {
                var dir = Path.GetDirectoryName(dlg.FileName);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) picked = dir;
            }
        }
        catch { }

        var core = View.CoreWebView2;
        if (core is null) return;
        try
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(
                new { type = "pickDirResult", path = picked ?? string.Empty }));
        }
        catch { }
    }

    /* ==========================================================================
       兜底界面（WebView2 缺失或起不来时）
       ========================================================================== */

    private void ShowFallback(Exception ex)
    {
        Fallback.Visibility = Visibility.Visible;
        View.Visibility = Visibility.Collapsed;

        var missing = IsWebView2Missing(ex);
        FallbackTitle.Text = missing ? "缺少 WebView2 运行时" : "内置浏览器初始化失败";
        FallbackDetail.Text = (missing
            ? "打卡页面运行在 Microsoft Edge WebView2 之上，当前系统未检测到它。"
              + "点「打开下载页」安装（免费、体积很小），装好后重新打开本程序即可。"
            : "初始化时发生错误：" + ex.Message)
            + Environment.NewLine + Environment.NewLine
            + "技术细节已记录到：" + Path.Combine(_shellDir, "error.log");
    }

    private static bool IsWebView2Missing(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if ((e.GetType().FullName ?? string.Empty)
                .Contains("WebView2RuntimeNotFound", StringComparison.OrdinalIgnoreCase))
                return true;

            // ERROR_FILE_NOT_FOUND：运行时整个不存在
            if (e is COMException com && (uint)com.HResult == 0x80070002) return true;
        }
        return false;
    }

    private void OnFallbackDrag(object sender, MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { }
    }

    private void OnFallbackClose(object sender, RoutedEventArgs e) => Close();

    private void OnOpenWebView2Download(object sender, RoutedEventArgs e)
        => OpenExternal(WebView2RuntimeUrl);
}

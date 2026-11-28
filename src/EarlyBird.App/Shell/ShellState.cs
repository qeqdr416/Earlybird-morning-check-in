using System.IO;
using System.Text.Json;
using System.Windows;

namespace EarlyBird.App;

/// <summary>
/// 外壳自己的少量持久化状态：窗口位置/尺寸、是否最大化、上次用的主题。
/// 放在 <数据根>\shell.json（优先发行版文件夹 UserData\，见 Shell/Paths.cs）——
/// 与网页数据（WebView2 的 localStorage）同根不同文件，互不干扰。
/// </summary>
internal sealed class ShellState
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 830;
    public bool Maximized { get; set; }
    public string Theme { get; set; } = "light";

    /// <summary>与网页 --bg 对齐，窗口初始化期间露出来的底色不会跳。</summary>
    public bool IsDark => string.Equals(Theme, "dark", StringComparison.OrdinalIgnoreCase);

    private static string Dir => Paths.ShellDir;

    private static string FilePath => Path.Combine(Dir, "shell.json");

    public static ShellState Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<ShellState>(File.ReadAllText(FilePath));
                if (s is not null) return s;
            }
        }
        catch { /* 配置坏了不该拦着程序启动，落回默认值 */ }
        return new ShellState();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 无写入权限时静默放弃，不影响使用 */ }
    }

    /// <summary>摆到上次的位置；那块区域已不在虚拟桌面内（换显示器 / 拔扩展屏）就退回居中。</summary>
    public void ApplyTo(Window window)
    {
        window.Width = Math.Max(window.MinWidth, Width);
        window.Height = Math.Max(window.MinHeight, Height);

        if (double.IsNaN(Left) || double.IsNaN(Top)) return;   // 用 XAML 的 CenterScreen
        if (!OverlapsVirtualDesktop(Left, Top, window.Width, window.Height)) return;

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = Left;
        window.Top = Top;
    }

    /// <summary>记录当前窗口状态；最大化时记「还原后」的矩形，否则下次还原会跑到屏幕外。</summary>
    public void CaptureFrom(Window window)
    {
        var r = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)
            : window.RestoreBounds;

        if (r.Width >= 200 && r.Height >= 200 && !double.IsNaN(r.Left) && !double.IsNaN(r.Top))
        {
            Left = r.Left;
            Top = r.Top;
            Width = r.Width;
            Height = r.Height;
            Maximized = window.WindowState == WindowState.Maximized;
        }
    }

    /// <summary>与虚拟桌面至少留出 100×100 的交集 —— 否则窗口等于开在了看不见的地方。</summary>
    private static bool OverlapsVirtualDesktop(double left, double top, double width, double height)
    {
        const double need = 100;
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vr = vl + SystemParameters.VirtualScreenWidth;
        var vb = vt + SystemParameters.VirtualScreenHeight;

        var x = Math.Max(left, vl);
        var y = Math.Max(top, vt);
        var r = Math.Min(left + width, vr);
        var b = Math.Min(top + height, vb);
        return r - x >= need && b - y >= need;
    }
}

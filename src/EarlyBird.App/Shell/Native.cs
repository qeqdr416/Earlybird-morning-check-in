using System.Runtime.InteropServices;

namespace EarlyBird.App;

/// <summary>
/// 无边框窗口必须自己补的几件 Win32 活儿：
///   1) WM_GETMINMAXINFO —— 否则 WindowStyle=None 的窗口最大化会盖住任务栏；
///      同时把「最大拖拽尺寸」钉在显示器工作区上，不允许拉到比屏幕还大
///   2) DwmSetWindowAttribute —— Win11 下的窗口圆角与 1px 边框色（随主题/激活态/最大化切换）
///   3) 缩放会话用的 SetWindowPos（单次调用替代四个 WPF 属性 setter，一帧只有一次原生窗口操作）
///   4) 拖动结束（WM_EXITSIZEMOVE）后的「夹回屏幕」：GetWindowRect + 工作区矩形
/// </summary>
internal static class Native
{
    // ---- WM_GETMINMAXINFO / 移动循环 / 原生非客户区拖动与缩放 ----
    public const int WM_GETMINMAXINFO = 0x0024;
    public const int WM_NCLBUTTONDOWN = 0x00A1;
    public const int WM_ENTERSIZEMOVE = 0x0231;
    public const int WM_EXITSIZEMOVE = 0x0232;
    private const int MONITOR_DEFAULTTONEAREST = 2;

    public const int HTCAPTION = 2;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;

    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;
    private const int SM_SWAPBUTTON = 23;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public static bool IsPrimaryMouseButtonDown()
    {
        var vk = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON;
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    public static IntPtr MakeLParam(int x, int y) =>
        (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));

    public static void StartNativeMove(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsPrimaryMouseButtonDown()) return;
        ReleaseCapture();
        var lParam = GetCursorPos(out var pt) ? MakeLParam(pt.X, pt.Y) : IntPtr.Zero;
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, lParam);
    }

    public static void StartNativeResize(IntPtr hwnd, string edge)
    {
        if (hwnd == IntPtr.Zero || !IsPrimaryMouseButtonDown()) return;
        var ht = edge switch
        {
            "w" => HTLEFT,
            "e" => HTRIGHT,
            "n" => HTTOP,
            "nw" => HTTOPLEFT,
            "ne" => HTTOPRIGHT,
            "s" => HTBOTTOM,
            "sw" => HTBOTTOMLEFT,
            "se" => HTBOTTOMRIGHT,
            _ => 0
        };
        if (ht == 0) return;
        ReleaseCapture();
        var lParam = GetCursorPos(out var pt) ? MakeLParam(pt.X, pt.Y) : IntPtr.Zero;
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)ht, lParam);
    }

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;

    /// <summary>取窗口所在（最近的）显示器的工作区；失败返回 null。</summary>
    public static MONITORINFO? MonitorInfoOfWindow(IntPtr hwnd)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return null;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(monitor, ref mi) ? mi : null;
    }

    /// <summary>
    /// 把最大化的目标矩形钉在显示器「工作区」上（即排除任务栏），
    /// 并把拖拽尺寸的上下限一起交给系统：下限跟随 MinWidth/MinHeight，
    /// 上限就是工作区 —— 窗口永远不允许被拉得比屏幕还大。
    /// 注意：这里全部是设备像素，先由调用方把 DIP 换算好。
    /// </summary>
    public static void ClampMaximizedSize(IntPtr hwnd, IntPtr lParam,
                                          int minTrackWidth, int minTrackHeight)
    {
        var mi = MonitorInfoOfWindow(hwnd);
        if (mi is null) return;

        var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var work = mi.Value.rcWork;
        var full = mi.Value.rcMonitor;

        // 最大化：铺满工作区，而不是整块屏幕（否则会盖住任务栏）
        info.ptMaxPosition.X = work.Left - full.Left;
        info.ptMaxPosition.Y = work.Top - full.Top;
        info.ptMaxSize.X = work.Right - work.Left;
        info.ptMaxSize.Y = work.Bottom - work.Top;
        info.ptMinTrackSize.X = minTrackWidth;
        info.ptMinTrackSize.Y = minTrackHeight;
        info.ptMaxTrackSize.X = work.Right - work.Left;
        info.ptMaxTrackSize.Y = work.Bottom - work.Top;

        Marshal.StructureToPtr(info, lParam, true);
    }

    // ---- DWM（Win11 圆角 + 边框色；Win10 上调用会返回失败，忽略即可）----
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>常态圆角；最大化切直角（顶在屏幕边上的圆角看起来是破的）。</summary>
    public static void SetRounded(IntPtr hwnd, bool rounded)
    {
        if (!IsWindows11) return;
        var pref = rounded ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
        try { DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)); }
        catch { }
    }

    /// <summary>color 为 0xRRGGBB；传 null 表示不要边框（最大化时用，屏幕边缘不描线）。</summary>
    public static void SetBorder(IntPtr hwnd, int? rgb)
    {
        if (!IsWindows11) return;
        int value;
        if (rgb is null)
        {
            value = DWMWA_COLOR_NONE;
        }
        else
        {
            var c = rgb.Value;
            // DWM 要的是 COLORREF（0x00BBGGRR）
            value = ((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF);
        }
        try { DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref value, sizeof(int)); }
        catch { }
    }
}

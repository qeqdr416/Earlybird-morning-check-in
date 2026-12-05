using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace EarlyBird.App;

public partial class App : Application
{
    /// <summary>全局异常都写到这里，方便用户回传：<数据根>\error.log（优先发行版 UserData\，见 Shell/Paths.cs）</summary>
    private static readonly string LogPath = Path.Combine(Paths.ShellDir, "error.log");
    private static readonly TimeSpan AutoStartBegin = new(5, 0, 0);
    private static readonly TimeSpan AutoStartEnd = new(7, 30, 59);

    private static bool IsWithinAutoStartWindow(DateTime now)
    {
        var t = now.TimeOfDay;
        return t >= AutoStartBegin && t <= AutoStartEnd;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var isAutoStart = e.Args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
        if (isAutoStart && !IsWithinAutoStartWindow(DateTime.Now))
        {
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log("AppDomain", args.ExceptionObject as Exception);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("Dispatcher", e.Exception);
        e.Handled = true;   // 一个界面异常不该把已经打了一半的卡直接崩掉
    }

    private static void Log(string source, Exception? ex)
    {
        if (ex is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            var sb = new StringBuilder();
            sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ")
              .Append(source).AppendLine().AppendLine(ex.ToString()).AppendLine();
            File.AppendAllText(LogPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }
}

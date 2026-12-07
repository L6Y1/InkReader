using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace InkReader.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    /// <summary>崩溃日志目录（%LOCALAPPDATA%\InkReader\logs）。</summary>
    private static string LogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "InkReader", "logs");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainException;
        base.OnStartup(e);
    }

    // UI 线程异常：记录并阻止进程直接退出，给用户保存状态的机会
    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("Dispatcher", e.Exception);
        e.Handled = true; // 继续运行；多数为面板交互类异常，不应让阅读器整体崩溃
        MessageBox.Show(
            "发生了一个未处理的异常，已写入崩溃日志，程序将继续运行。\n\n" + e.Exception.Message,
            "墨阅 · 异常", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // 后台任务未观察异常：只记录（.NET 中这类异常不直接终止进程，但应留痕）
    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("UnobservedTask", e.Exception);
        e.SetObserved();
    }

    // 非 UI 线程致命异常：记录后交由默认行为终止
    private void OnAppDomainException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            WriteCrashLog("AppDomain", ex);
    }

    private static void WriteCrashLog(string source, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            string file = Path.Combine(LogDir, $"crash-{DateTime.Now:yyyyMMdd}.log");
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] source={source}");
            sb.AppendLine(ex.ToString());
            sb.AppendLine(new string('-', 60));
            File.AppendAllText(file, sb.ToString());
        }
        catch
        {
            // 日志失败不二次崩溃
        }
    }
}

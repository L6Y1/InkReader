using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.Data.Services;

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

    /// <summary>
    /// 创建数据层服务。Debug 版本在设置了 INKREADER_PROBE 时使用探针输出目录中的临时数据库，
    /// 每次运行前清空，走查探针因此不会读写正式数据库（ISS-002）。
    /// </summary>
    internal static LibraryService OpenLibrary()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("INKREADER_PROBE") is { Length: > 0 } probeDir)
        {
            string dataDir = Path.Combine(probeDir, "data");
            if (Directory.Exists(dataDir))
                Directory.Delete(dataDir, recursive: true);
            Directory.CreateDirectory(dataDir);
            return LibraryService.OpenAt(Path.Combine(dataDir, "inkreader.db"));
        }
#endif
        return LibraryService.OpenDefault();
    }

    /// <summary>组装入口：创建数据层服务、设置存储和视图模型，再把主窗口显示出来。</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainException;
        base.OnStartup(e);

        var library = OpenLibrary();
        var messenger = WeakReferenceMessenger.Default;
        var store = new SettingsStore(library);
#if DEBUG
        // 探针模式下给豆包目录拉取注入确定的假响应，避免走查触发真实网络请求（ISS-002）。
        Services.Speech.SpeechSettingsStore speechSettings =
            Environment.GetEnvironmentVariable("INKREADER_PROBE") is { Length: > 0 }
                ? Diagnostics.UiProbe.CreateSpeechSettings(store, library)
                : new(store, library);
#else
        var speechSettings = new Services.Speech.SpeechSettingsStore(store, library);
#endif
        var shell = new ShellViewModel(
            library,
            store,
            new TtsService(),
            speechSettings,
            new DialogService(),
            messenger);
        var window = new MainWindow { DataContext = shell };
        MainWindow = window;
        window.Show();
        _ = InitializeAsync(shell, window, library, store);
    }

    /// <summary>读入设置、刷新书架；调试版在设置了 INKREADER_PROBE 时接着运行走查探针。</summary>
    private static async Task InitializeAsync(
        ShellViewModel shell, MainWindow window, LibraryService library, SettingsStore store)
    {
        try
        {
            await shell.InitializeAsync();
#if DEBUG
            if (Environment.GetEnvironmentVariable("INKREADER_PROBE") is { Length: > 0 } probeDir)
                await new Diagnostics.UiProbe(window, shell, library, store).RunAsync(probeDir);
#endif
        }
        catch (Exception ex)
        {
            WriteCrashLog("Startup", ex);
            MessageBox.Show(
                "启动时发生异常，已写入崩溃日志。\n\n" + ex.Message,
                "墨阅 · 异常", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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

    internal static void WriteCrashLog(string source, Exception ex)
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

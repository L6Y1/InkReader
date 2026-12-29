using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App;

/// <summary>
/// 主窗口（UI v2「墨·纸·印」）：书架、阅读页、抽屉、提示消息和确认框的容器。
/// 窗口本身只做三件事：接收拖放的文件、把标题跟视图模型同步、在关闭之前保存状态。
/// </summary>
public partial class MainWindow : Window
{
    private bool _shutdownDone;

    public MainWindow()
    {
        InitializeComponent();
    }

    // ---- 确认框：淡入、卡片从 95% 放大到 100%；关闭时淡出后收起 ----

    private ShellViewModel? _shell;

    private void OnShellDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_shell is not null) _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell = e.NewValue as ShellViewModel;
        if (_shell is not null) _shell.PropertyChanged += OnShellPropertyChanged;
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_shell is null || e.PropertyName != nameof(ShellViewModel.IsConfirmVisible)) return;
        if (_shell.IsConfirmVisible) ShowConfirm();
        else HideConfirm();
    }

    private void ShowConfirm()
    {
        ConfirmOverlay.Visibility = Visibility.Visible;
        ConfirmOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ConfirmCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        ConfirmCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
    }

    private void HideConfirm()
    {
        if (ConfirmOverlay.Visibility != Visibility.Visible) return;
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
        anim.Completed += (_, _) =>
        {
            if (ConfirmOverlay.Opacity == 0) ConfirmOverlay.Visibility = Visibility.Collapsed;
        };
        ConfirmOverlay.BeginAnimation(OpacityProperty, anim);
    }

    /// <summary>外部文件或文件夹拖经过窗口时显示可放置光标。</summary>
    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>拖进窗口的 TXT 文件或文件夹交给外壳导入。</summary>
    private void OnFileDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths
            && DataContext is ShellViewModel shell)
        {
            e.Handled = true;
            _ = shell.ImportDroppedPathsAsync(paths);
        }
    }

    /// <summary>
    /// 关闭窗口之前先保存阅读位置和尚未写入的设置，保存完成后再真正关闭。
    /// 程序退出（Application.Shutdown）时关闭请求不能取消，这种情况由 <see cref="OnClosed"/> 兜底。
    /// </summary>
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_shutdownDone) return;
        e.Cancel = true;
        _ = ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        try
        {
            if (DataContext is ShellViewModel shell)
                await shell.ShutdownAsync();
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("Shutdown", ex);
        }
        finally
        {
            _shutdownDone = true;
            // 保存流程可能全部同步完成，此时仍处在 Closing 的处理栈里；取消标记刚置位，
            // 直接 Close() 会被 WPF 以「窗口正在关闭」拒绝，窗口就永远关不掉（BUG-04）。
            // 让出一次消息循环，等 Closing 返回之后再真正关闭。
            await Dispatcher.Yield(DispatcherPriority.Background);
            try
            {
                if (IsVisible) Close();
            }
            catch (Exception ex)
            {
                App.WriteCrashLog("Shutdown/Close", ex);
            }
        }
    }

    /// <summary>兜底：窗口已经关闭（例如程序退出）时，尽力保存一次。</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (!_shutdownDone && DataContext is ShellViewModel shell)
            _ = shell.ShutdownAsync();
    }
}

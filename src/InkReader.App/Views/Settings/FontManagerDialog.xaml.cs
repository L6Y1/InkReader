using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using InkReader.App.ViewModels;
using InkReader.App.ViewModels.Settings;

namespace InkReader.App.Views.Settings;

/// <summary>
/// 正文字体设置居中弹窗（纯视觉：遮罩点击关闭、滚动抑制与防抖更新样张预览）。
/// 滚动时行会滑过静止的鼠标下方，若每次 MouseEnter 都立刻切换预览字体，
/// 会触发频繁字体整形并造成闪动；因此滚动期间忽略悬停，停下后再防抖更新预览。
/// </summary>
public partial class FontManagerDialog : UserControl
{
    private const long ScrollSuppressMs = 180;
    private readonly DispatcherTimer _hoverTimer;
    private FontOptionVm? _pendingPreview;
    private long _lastScrollTick;

    public FontManagerDialog()
    {
        InitializeComponent();
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(65),
        };
        _hoverTimer.Tick += OnHoverTimerTick;

        FontManagerList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnListScrollChanged));

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                FontSearchBox?.Focus();
            }
            else
            {
                _hoverTimer.Stop();
                _pendingPreview = null;
            }
        };
    }

    private void OnMaskMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is FontManagerViewModel vm)
        {
            vm.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) < 0.01) return;
        _lastScrollTick = Environment.TickCount64;
        _hoverTimer.Stop();
        _pendingPreview = null;
    }

    private void OnRowMouseEnter(object sender, MouseEventArgs e)
    {
        if (Environment.TickCount64 - _lastScrollTick < ScrollSuppressMs) return;
        if (sender is FrameworkElement { DataContext: FontOptionVm font })
        {
            _pendingPreview = font;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }
    }

    private void OnHoverTimerTick(object? sender, EventArgs e)
    {
        _hoverTimer.Stop();
        if (Environment.TickCount64 - _lastScrollTick < ScrollSuppressMs) return;
        if (_pendingPreview is { } font && DataContext is FontManagerViewModel vm)
            vm.SetPreviewFont(font);
    }
}

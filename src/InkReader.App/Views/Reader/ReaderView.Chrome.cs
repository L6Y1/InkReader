using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 阅读页 · 自动隐藏边栏（chrome）、底栏进度条拖动/点击定位与跳转回退提示。
/// </summary>
public partial class ReaderView
{
    private readonly DispatcherTimer _chromeHideDelay;
    private bool _chromePinned;
    private bool _chromeVisible;

    private static readonly TimeSpan ChromeHideDelay = TimeSpan.FromMilliseconds(320);
    internal static readonly TimeSpan ChromeWakeGrace = TimeSpan.FromMilliseconds(2400);

    private const double ChromeEdgeBand = 10;
    private const double ChromeHullPadX = 24;
    private const double ChromeHullPadY = 12;

    internal const double BottomProgressRatio = 0.48;
    internal const double BottomProgressMin = 160;
    internal const double BottomProgressMax = 500;
    internal const double BottomSlotWidth = 120;

    private readonly DispatcherTimer _jumpBackTimer;

    internal bool ChromeVisible => _chromeVisible;
    internal bool ChromePinned => _chromePinned;
    internal void PinChrome(bool pinned) => _chromePinned = pinned;

    private void OnProgressDragStarted(object sender, DragStartedEventArgs e)
        => _vm?.BeginSeekCommand.Execute(null);

    private void OnProgressValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_vm is { IsDraggingProgress: true })
            _vm.PreviewSeek(e.NewValue);
    }

    private void OnProgressDragCommitted(object sender, DragCompletedEventArgs e)
        => _ = CommitDragAsync();

    private async Task CommitDragAsync()
    {
        if (_vm is null) return;
        await _vm.CommitSeekCommand.ExecuteAsync(ProgressSlider.Value);
        ShowChrome(ChromeWakeGrace);
    }

    private void OnBottomBarClicked(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || _vm.IsDraggingProgress) return;
        if (IsInsideThumb(e.OriginalSource as DependencyObject)) return;
        if (ProgressSlider.Template.FindName("PART_Track", ProgressSlider) is not Track track) return;

        Point pt = e.GetPosition(track);
        if (pt.X < 0 || pt.X > track.ActualWidth) return;

        e.Handled = true;
        _ = SeekAtBarPointAsync(pt);
    }

    internal async Task SeekAtBarPointAsync(Point pointInTrack)
    {
        if (_vm is null) return;
        double pct = PercentAtPoint(pointInTrack);
        ProgressSlider.Value = pct;
        await _vm.SeekToPercentCommand.ExecuteAsync(pct);
        ShowChrome(ChromeWakeGrace);
    }

    internal double PercentAtPoint(Point pointInTrack)
    {
        if (ProgressSlider.Template.FindName("PART_Track", ProgressSlider) is not Track track)
            return ProgressSlider.Value;
        return Math.Clamp(track.ValueFromPoint(pointInTrack),
                          ProgressSlider.Minimum, ProgressSlider.Maximum);
    }

    private bool IsInsideThumb(DependencyObject? node)
    {
        while (node is Visual && !ReferenceEquals(node, ChromeBottom))
        {
            if (node is Thumb) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void ShowJumpBackCore()
    {
        if (JumpBack.Visibility != Visibility.Visible)
        {
            JumpBack.Visibility = Visibility.Visible;
            JumpBackShift.Y = 8;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        JumpBack.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(250)));
        JumpBackShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        _jumpBackTimer.Stop();
        _jumpBackTimer.Start();
    }

    private void HideJumpBackCore()
    {
        if (JumpBack.Visibility != Visibility.Visible) return;
        _jumpBackTimer.Stop();
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        anim.Completed += (_, _) =>
        {
            if (JumpBack.Opacity == 0) JumpBack.Visibility = Visibility.Collapsed;
        };
        JumpBack.BeginAnimation(OpacityProperty, anim);
    }

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (!IsVisible) return;

        if (InChromeTrigger(e.GetPosition(ReaderPanel)))
        {
            _chromeHideDelay.Stop();
            ShowChrome();
        }
        else if (_chromeVisible && !_chromePinned && !IsDrawerOpen
                 && Mouse.LeftButton != MouseButtonState.Pressed)
        {
            _chromeHideDelay.Interval = ChromeHideDelay;
            _chromeHideDelay.Start();
        }
    }

    private bool IsDrawerOpen => Window.GetWindow(this)?.DataContext is ShellViewModel { IsDrawerOpen: true };

    private void UpdateBottomBarMetrics()
    {
        double avail = ReaderPanel.ActualWidth
                       - ChromeBottom.Margin.Left - ChromeBottom.Margin.Right;
        if (avail <= 0) return;

        double sliderWidth = Math.Clamp(Math.Round(avail * BottomProgressRatio),
                                        BottomProgressMin, BottomProgressMax);
        ProgressSlider.Width = sliderWidth;
        ChromeTop.Width = ChromeBottom.BorderThickness.Left + ChromeBottom.BorderThickness.Right
                          + ChromeBottom.Padding.Left + ChromeBottom.Padding.Right
                          + sliderWidth + PageInfo.Margin.Left + BottomSlotWidth;
    }

    private void OnRootMouseLeave(object sender, MouseEventArgs e)
    {
        if (!IsVisible || _chromePinned || IsDrawerOpen) return;
        if (Mouse.LeftButton == MouseButtonState.Pressed) return;

        Point p = Mouse.GetPosition(ReaderPanel);
        if (p.X >= 0 && p.Y >= 0 && p.X <= ReaderPanel.ActualWidth && p.Y <= ReaderPanel.ActualHeight) return;

        _chromeHideDelay.Stop();
        HideChrome();
    }

    internal bool InChromeTrigger(Point p)
    {
        double w = ReaderPanel.ActualWidth, h = ReaderPanel.ActualHeight;
        if (w <= 0 || h <= 0) return false;
        if (InCaptionButtons(p)) return false;
        if (p.Y <= ChromeEdgeBand || p.Y >= h - ChromeEdgeBand) return true;
        return InChromeHull(ChromeTop, p) || InChromeHull(ChromeBottom, p);
    }

    private bool InCaptionButtons(Point p)
    {
        if (ReaderCaptionButtons is null || !ReaderCaptionButtons.IsVisible
            || ReaderCaptionButtons.ActualWidth <= 0 || ReaderCaptionButtons.ActualHeight <= 0)
            return false;
        Point origin = ReaderCaptionButtons.TranslatePoint(new Point(0, 0), ReaderPanel);
        return new Rect(origin.X, origin.Y, ReaderCaptionButtons.ActualWidth, ReaderCaptionButtons.ActualHeight)
            .Contains(p);
    }

    private void OnReaderDragBandMouseDown(object sender, MouseButtonEventArgs e)
        => Services.WindowChromeHelper.BeginDragOrToggleMaximize(this, e);

    private void OnReaderCaptionMouseEnter(object sender, MouseEventArgs e)
        => UpdateReaderCaptionOpacity();

    private void OnReaderCaptionMouseLeave(object sender, MouseEventArgs e)
        => UpdateReaderCaptionOpacity();

    private void UpdateReaderCaptionOpacity()
    {
        if (ReaderCaptionButtons is null) return;
        double target = (_chromeVisible || ReaderCaptionButtons.IsMouseOver) ? 1.0 : 0.35;
        ReaderCaptionButtons.BeginAnimation(OpacityProperty,
            new DoubleAnimation(target, TimeSpan.FromMilliseconds(160)));
    }

    private bool InChromeHull(FrameworkElement bar, Point p)
    {
        if (bar.ActualWidth <= 0 || bar.ActualHeight <= 0) return false;
        Point origin = bar.TranslatePoint(new Point(0, 0), ReaderPanel);
        return new Rect(
            origin.X - ChromeHullPadX,
            origin.Y - ChromeHullPadY,
            bar.ActualWidth + ChromeHullPadX * 2,
            bar.ActualHeight + ChromeHullPadY * 2).Contains(p);
    }

    private bool PointerInChromeTrigger()
    {
        if (!IsVisible || !ReaderPanel.IsMouseOver) return false;
        return InChromeTrigger(Mouse.GetPosition(ReaderPanel));
    }

    internal void ShowChrome(TimeSpan? grace = null)
    {
        _chromeHideDelay.Stop();

        if (!_chromeVisible)
        {
            _chromeVisible = true;
            ChromeTop.IsHitTestVisible = true;
            ChromeBottom.IsHitTestVisible = true;
            FadeChrome(1);
        }

        if (_chromePinned || IsDrawerOpen || PointerInChromeTrigger()) return;

        _chromeHideDelay.Interval = grace ?? ChromeHideDelay;
        _chromeHideDelay.Start();
    }

    internal void HideChrome(bool force = false)
    {
        _chromeHideDelay.Stop();
        if (!force && (_chromePinned || IsDrawerOpen)) return;

        _chromeVisible = false;
        FadeChrome(0);
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!_chromeVisible) { ChromeTop.IsHitTestVisible = false; ChromeBottom.IsHitTestVisible = false; }
        };
        t.Start();
    }

    internal void ToggleChromeByTap()
    {
        if (_chromePinned)
        {
            _chromePinned = false;
            HideChrome(force: true);
            return;
        }
        _chromePinned = true;
        ShowChrome();
    }

    private static void OnToggleChromeLockExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (sender is not ReaderView view) return;
        view._chromePinned = !view._chromePinned;
        if (view._chromePinned) view.ShowChrome();
        else if (!view.PointerInChromeTrigger()) view.ShowChrome(ChromeWakeGrace);
        if (Window.GetWindow(view)?.DataContext is ShellViewModel shell)
            shell.ShowToast(view._chromePinned ? "工具栏已锁定" : "工具栏恢复自动隐藏");
        e.Handled = true;
    }

    private void FadeChrome(double to)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        ChromeTop.BeginAnimation(OpacityProperty, fade);
        ChromeBottom.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)));

        ChromeTopShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to == 0 ? -12 : 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        ChromeBottomShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(to == 0 ? 10 : 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });

        double running = to == 0 ? 1 : 0;
        HeadHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(running, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        UpdateReaderCaptionOpacity();
        FootHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(running, TimeSpan.FromMilliseconds(200)));
    }
}

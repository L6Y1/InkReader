using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using InkReader.App.Controls;
using InkReader.App.Themes;

namespace InkReader.App.Services;

/// <summary>
/// 无边框 WindowChrome 辅助器：
/// 1. 最大化时按当前显示器 DPI 精确补偿溢出边框内边距，防止内容/滚动条裁边；
/// 2. 在 Windows 11 上将最大化按钮区域标记为 HTMAXBUTTON 以保留原生 Snap Layouts 悬停分屏菜单；
/// 3. 随主题同步 DWM 窗口边框色与深/浅模式标志。
/// </summary>
public static class WindowChromeHelper
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(WindowChromeHelper),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int WmNcMouseLeave = 0x02A2;
    private const int HtMaxButton = 9;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;

    private const int SmCxFrame = 32;
    private const int SmCyFrame = 33;
    private const int SmCxPaddedBorder = 92;

    private static readonly List<WeakReference<WindowCaptionButtons>> CaptionControls = [];
    private static readonly ConditionalWeakTable<Window, WindowStateTracker> Trackers = new();

    internal static void RegisterCaptionButtons(WindowCaptionButtons control)
    {
        CaptionControls.RemoveAll(wr => !wr.TryGetTarget(out _));
        CaptionControls.Add(new WeakReference<WindowCaptionButtons>(control));
    }

    internal static void UnregisterCaptionButtons(WindowCaptionButtons control)
        => CaptionControls.RemoveAll(wr => !wr.TryGetTarget(out var target) || ReferenceEquals(target, control));

    /// <summary>供书架/阅读页顶栏空白处调用：左键双击切换最大化，单击拖动窗口。</summary>
    public static void BeginDragOrToggleMaximize(DependencyObject source, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var window = Window.GetWindow(source);
        if (window is null) return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize(window);
            e.Handled = true;
            return;
        }

        try
        {
            window.DragMove();
            e.Handled = true;
        }
        catch (InvalidOperationException)
        {
            // 鼠标已松开或处于非活动拖拽状态时忽略
        }
    }

    internal static void ToggleMaximize(Window window)
        => window.WindowState = window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window || e.NewValue is not true) return;
        if (Trackers.TryGetValue(window, out _)) return;

        var tracker = new WindowStateTracker(window);
        Trackers.Add(window, tracker);
        tracker.Attach();
    }

    private sealed class WindowStateTracker(Window window)
    {
        private HwndSource? _source;
        private WindowCaptionButtons? _hoveredButtons;
        private bool _maxPressed;

        public void Attach()
        {
            window.SourceInitialized += OnSourceInitialized;
            window.StateChanged += OnStateChanged;
            window.Closed += OnClosed;
            ThemeService.ThemeChanged += OnThemeChanged;

            if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
                HookHwnd();
        }

        private void OnSourceInitialized(object? sender, EventArgs e) => HookHwnd();

        private void HookHwnd()
        {
            if (_source is not null) return;
            _source = PresentationSource.FromVisual(window) as HwndSource;
            _source?.AddHook(WndProc);
            ApplyMaximizePadding();
            ApplyDwmBorder(ThemeService.CurrentTheme);
        }

        private void OnStateChanged(object? sender, EventArgs e)
        {
            _maxPressed = false;
            ClearMaxHover();
            ApplyMaximizePadding();
        }

        private void OnThemeChanged(object? sender, ReaderTheme theme) => ApplyDwmBorder(theme);

        private void OnClosed(object? sender, EventArgs e)
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            window.SourceInitialized -= OnSourceInitialized;
            window.StateChanged -= OnStateChanged;
            window.Closed -= OnClosed;
            _source?.RemoveHook(WndProc);
            _source = null;
        }

        private void ApplyMaximizePadding()
        {
            if (window.Content is not FrameworkElement root) return;
            if (window.WindowState != WindowState.Maximized)
            {
                root.Margin = new Thickness(0);
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(window);
            uint dpiX = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchX));
            int padX = GetSystemMetricsForDpi(SmCxFrame, dpiX) + GetSystemMetricsForDpi(SmCxPaddedBorder, dpiX);
            int padY = GetSystemMetricsForDpi(SmCyFrame, dpiX) + GetSystemMetricsForDpi(SmCxPaddedBorder, dpiX);
            root.Margin = new Thickness(
                padX / dpi.DpiScaleX,
                padY / dpi.DpiScaleY,
                padX / dpi.DpiScaleX,
                padY / dpi.DpiScaleY);
        }

        private void ApplyDwmBorder(ReaderTheme theme)
        {
            if (_source is null || _source.Handle == IntPtr.Zero) return;
            try
            {
                var bg = theme.Background;
                int dark = (bg.R * 0.299 + bg.G * 0.587 + bg.B * 0.114) < 128 ? 1 : 0;
                DwmSetWindowAttribute(_source.Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

                // COLORREF 格式：0x00BBGGRR
                var b = theme.Border;
                uint colorRef = (uint)(b.R | (b.G << 8) | (b.B << 16));
                DwmSetWindowAttribute(_source.Handle, DwmwaBorderColor, ref colorRef, sizeof(uint));
            }
            catch
            {
                // 旧版 Windows 10 不支持自定义边框色，静默忽略
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WmNcHitTest:
                {
                    var hit = FindMaxButtonUnderScreenPoint(lParam);
                    if (hit is not null)
                    {
                        SetMaxHover(hit);
                        handled = true;
                        return new IntPtr(HtMaxButton);
                    }
                    ClearMaxHover();
                    break;
                }
                case WmNcLButtonDown when wParam.ToInt32() == HtMaxButton:
                    _maxPressed = true;
                    handled = true;
                    return IntPtr.Zero;
                case WmNcLButtonUp when wParam.ToInt32() == HtMaxButton:
                    if (_maxPressed)
                    {
                        _maxPressed = false;
                        ToggleMaximize(window);
                    }
                    handled = true;
                    return IntPtr.Zero;
                case WmNcMouseLeave:
                    _maxPressed = false;
                    ClearMaxHover();
                    break;
            }
            return IntPtr.Zero;
        }

        private WindowCaptionButtons? FindMaxButtonUnderScreenPoint(IntPtr lParam)
        {
            int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
            int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
            var screenPt = new Point(x, y);

            foreach (var wr in CaptionControls)
            {
                if (!wr.TryGetTarget(out var ctrl) || !ctrl.IsVisible) continue;
                if (!ReferenceEquals(Window.GetWindow(ctrl), window)) continue;
                if (ctrl.HitTestMaximizeButton(screenPt)) return ctrl;
            }
            return null;
        }

        private void SetMaxHover(WindowCaptionButtons target)
        {
            if (ReferenceEquals(_hoveredButtons, target)) return;
            ClearMaxHover();
            _hoveredButtons = target;
            _hoveredButtons.SetMaximizeHovered(true);
        }

        private void ClearMaxHover()
        {
            if (_hoveredButtons is null) return;
            _hoveredButtons.SetMaximizeHovered(false);
            _hoveredButtons = null;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);
}

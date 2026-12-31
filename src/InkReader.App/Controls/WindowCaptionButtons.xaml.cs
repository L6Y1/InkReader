using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using InkReader.App.Services;

namespace InkReader.App.Controls;

/// <summary>自绘窗口控制三键（最小化 / 最大化·还原 / 关闭）。</summary>
public partial class WindowCaptionButtons : UserControl
{
    private Window? _host;

    public WindowCaptionButtons()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowChromeHelper.RegisterCaptionButtons(this);
        var window = Window.GetWindow(this);
        if (window is not null && !ReferenceEquals(_host, window))
        {
            if (_host is not null) _host.StateChanged -= OnWindowStateChanged;
            _host = window;
            _host.StateChanged += OnWindowStateChanged;
        }
        UpdateMaximizeGlyph();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        WindowChromeHelper.UnregisterCaptionButtons(this);
        if (_host is not null)
        {
            _host.StateChanged -= OnWindowStateChanged;
            _host = null;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMaximizeGlyph();

    private void UpdateMaximizeGlyph()
    {
        bool maximized = _host?.WindowState == WindowState.Maximized;
        MaxGlyph.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        string label = maximized ? "向下还原" : "最大化";
        MaxButton.ToolTip = label;
        AutomationProperties.SetName(MaxButton, label);
    }

    internal bool HitTestMaximizeButton(Point screenPoint)
    {
        if (!MaxButton.IsVisible || MaxButton.ActualWidth <= 0 || MaxButton.ActualHeight <= 0)
            return false;
        var topLeft = MaxButton.PointToScreen(new Point(0, 0));
        var bottomRight = MaxButton.PointToScreen(new Point(MaxButton.ActualWidth, MaxButton.ActualHeight));
        return new Rect(topLeft, bottomRight).Contains(screenPoint);
    }

    internal void SetMaximizeHovered(bool hovered)
    {
        if (hovered)
        {
            MaxButton.SetResourceReference(BackgroundProperty, "Ink.Surface2");
            MaxButton.SetResourceReference(ForegroundProperty, "Ink.Text");
        }
        else
        {
            MaxButton.ClearValue(BackgroundProperty);
            MaxButton.ClearValue(ForegroundProperty);
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        if (_host is not null) _host.WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (_host is not null) WindowChromeHelper.ToggleMaximize(_host);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _host?.Close();
}

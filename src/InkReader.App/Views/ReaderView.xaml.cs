using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.Text;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 阅读页视图。阅读位置、目录、书签和朗读都在 <see cref="ReaderViewModel"/> 里，
/// 这里只负责纯视觉的部分：
/// 工具栏和底栏的显隐与锁定（ReaderView.Chrome.cs）、
/// 九宫格点击区（ReaderView.TapZones.cs）、
/// 拖选与作者话折叠条（ReaderView.Selection.cs）、
/// 页眉页脚和分隔线随窗口变化的布局、把当前页交给版心控件绘制。
/// </summary>
public partial class ReaderView : UserControl
{
    public static readonly RoutedUICommand ToggleChromeLockCommand =
        new("锁定工具栏", "ToggleChromeLock", typeof(ReaderView));

    static ReaderView()
    {
        CommandManager.RegisterClassCommandBinding(typeof(ReaderView),
            new CommandBinding(ToggleChromeLockCommand, OnToggleChromeLockExecuted));
    }

    private ReaderViewModel? _vm;

    public ReaderView()
    {
        InitializeComponent();

        _chromeHideDelay = new DispatcherTimer { Interval = ChromeHideDelay };
        _chromeHideDelay.Tick += (_, _) => { _chromeHideDelay.Stop(); HideChrome(); };

        _jumpBackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _jumpBackTimer.Tick += (_, _) => _vm?.HideJumpBackCommand.Execute(null);

        ProgressSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnProgressDragStarted));
        ProgressSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnProgressDragCommitted));
        ChromeBottom.PreviewMouseLeftButtonDown += OnBottomBarClicked;

        DataContextChanged += (_, _) => Attach(DataContext as ReaderViewModel);
        Page.SizeChanged += (_, _) =>
        {
            _ = PushSpecAsync();
            UpdateRunningBands();
        };
        ReaderPanel.SizeChanged += (_, _) =>
        {
            UpdateBottomBarMetrics();
            UpdateRunningBands();
        };
        MouseMove += OnRootMouseMove;
        MouseLeave += OnRootMouseLeave;

        TapZoneGrid.PreviewMouseLeftButtonDown += OnPageMouseDown;
        TapZoneGrid.PreviewMouseMove += OnPageMouseMove;
        TapZoneGrid.PreviewMouseLeftButtonUp += OnPageMouseUp;
        TapZoneGrid.PreviewMouseRightButtonDown += OnPageRightButtonDown;
    }

    internal void FocusReader()
    {
        Focus();
        Keyboard.Focus(this);
    }

    private void Attach(ReaderViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnReaderPropertyChanged;
            _vm.Settings.Typography.PropertyChanged -= OnSettingsPropertyChanged;
            _vm.Settings.Running.PropertyChanged -= OnSettingsPropertyChanged;
            _vm.Settings.TapZones.MapChanged -= OnTapZoneMapChanged;
            _vm.Settings.TypesettingChanged -= OnTypesettingChanged;
        }

        _vm = vm;
        if (vm is null) return;

        vm.PropertyChanged += OnReaderPropertyChanged;
        vm.Settings.Typography.PropertyChanged += OnSettingsPropertyChanged;
        vm.Settings.Running.PropertyChanged += OnSettingsPropertyChanged;
        vm.Settings.TapZones.MapChanged += OnTapZoneMapChanged;
        vm.Settings.TypesettingChanged += OnTypesettingChanged;

        ApplySettingsToPage();
        BuildTapZones();
    }

    private void OnReaderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReaderViewModel.IsBookOpen):
                if (_vm?.IsBookOpen == true)
                {
                    UpdateLayout();
                    FocusReader();
                    _chromePinned = false;
                    _ = PushSpecAsync();
                    ShowChrome(ChromeWakeGrace);
                }
                break;
            case nameof(ReaderViewModel.CurrentPage):
                RenderPage();
                break;
            case nameof(ReaderViewModel.ProgressPercent):
                if (_vm is { IsDraggingProgress: false })
                    ProgressSlider.Value = _vm.ProgressPercent;
                break;
            case nameof(ReaderViewModel.JumpBackVisible):
                if (_vm?.JumpBackVisible == true) ShowJumpBackCore();
                else HideJumpBackCore();
                break;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => ApplySettingsAndRepaginate();

    private void OnTypesettingChanged(object? sender, EventArgs e)
        => ApplySettingsAndRepaginate();

    private void OnTapZoneMapChanged(object? sender, EventArgs e)
        => BuildTapZones();

    private void ApplySettingsAndRepaginate()
    {
        ApplySettingsToPage();
        _ = PushSpecAsync();
    }

    private void ApplySettingsToPage()
    {
        if (_vm is null) return;
        var settings = _vm.Settings;
        var typo = settings.Typography.Model;

        Page.FontSize = settings.FontSize;
        Page.LineSpacing = settings.LineSpacing;
        Page.ParagraphIndentMode = settings.IndentMode;
        Page.FontFamily = new FontFamily(settings.SelectedFont.Stack);
        Page.LetterSpacingEms = typo.LetterSpacing;
        Page.ParagraphGapEms = typo.ParaSpacing;
        Page.FontWeight = typo.FontWeight switch
        {
            300 => FontWeights.Light,
            500 => FontWeights.Medium,
            600 => FontWeights.SemiBold,
            _ => FontWeights.Normal,
        };
        Page.PagePadding = new Thickness(typo.BodyMl, typo.BodyMt, typo.BodyMr, typo.BodyMb);

        ApplyRunningLayout();
    }

    private void ApplyRunningLayout()
    {
        if (_vm is null) return;
        var typo = _vm.Settings.Typography.Model;
        var running = _vm.Settings.Running.Model;

        RunningHeadText.FontSize = running.FontSize;
        RunningFootLeft.FontSize = running.FontSize;
        RunningFootRight.FontSize = running.FontSize;
        RunningFootSingle.FontSize = running.FontSize;

        HeadHost.Visibility = running.HeadVisible ? Visibility.Visible : Visibility.Collapsed;
        FootHost.Visibility = running.FootVisible ? Visibility.Visible : Visibility.Collapsed;

        RunningHeadText.HorizontalAlignment = typo.HeadAlign switch
        {
            Core.Settings.HeadAlign.Center => HorizontalAlignment.Center,
            Core.Settings.HeadAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        bool split = typo.FootAlign == Core.Settings.FootAlign.Split;
        RunningFootLeft.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        RunningFootRight.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        RunningFootSingle.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
        RunningFootSingle.HorizontalAlignment = typo.FootAlign switch
        {
            Core.Settings.FootAlign.Center => HorizontalAlignment.Center,
            Core.Settings.FootAlign.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };

        HeadTextRow.Margin = new Thickness(0, typo.HeadMt, 0, 0);
        HeadGap.Height = typo.HeadMb;
        FootGap.Height = typo.FootMt;
        FootTextRow.Margin = new Thickness(0, 0, 0, typo.FootMb);

        HeadDivider.Visibility = typo.HeadDivider ? Visibility.Visible : Visibility.Collapsed;
        FootDivider.Visibility = typo.FootDivider ? Visibility.Visible : Visibility.Collapsed;

        UpdateRunningBands();
    }

    private async Task PushSpecAsync()
    {
        if (_vm is null || !_vm.IsBookOpen) return;

        if (Page.ActualHeight < Page.PagePadding.Top + Page.PagePadding.Bottom + 40)
            Page.UpdateLayout();

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var displayTypeface = new Typeface(Page.DisplayFontFamily,
            FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double firstPageReserve =
            TextLayoutEngine.SampleLineHeight(displayTypeface, Page.FontSize * 1.25, dpi)
            + Page.FontSize * 1.6;

        var spec = new PagerSpec(
            Math.Max(1, Page.ContentWidth),
            Math.Max(1, Page.ActualHeight - Page.PagePadding.Top - Page.PagePadding.Bottom),
            dpi,
            _vm.Settings.SelectedFont.Stack,
            Page.FontSize,
            Page.LineSpacing,
            Page.ParagraphIndentMode,
            Page.FontWeight.ToOpenTypeWeight(),
            Page.FontSize * Page.ParagraphGapEms,
            Page.FontSize * Page.LetterSpacingEms,
            firstPageReserve);

        await _vm.SetPagerSpecAsync(spec);
    }

    private void UpdateRunningBands()
    {
        double w = Page.ContentWidth;
        if (w > 1)
        {
            HeadTextRow.Width = w;
            FootTextRow.Width = w;
        }
        UpdateDividerGeometry();
    }

    private void UpdateDividerGeometry()
    {
        if (_vm is null) return;
        var typo = _vm.Settings.Typography.Model;
        double w = ReaderPanel.ActualWidth;
        if (w <= 1) return;
        HeadDivider.Width = Core.Settings.Typography.DividerLength(w, typo.HeadLen, typo.HeadMl, typo.HeadMr);
        FootDivider.Width = Core.Settings.Typography.DividerLength(w, typo.FootLen, typo.FootMl, typo.FootMr);
    }

    private void RenderPage()
    {
        var page = _vm?.CurrentPage;
        if (page is null) return;

        Page.ClearSelection();
        HideSpeakSelection();

        Page.PageText = page.Slice.Text;
        Page.PageStartsMidParagraph = page.Slice.StartsMidParagraph;
        Page.PageLines = WpfChapterPager.Layout(page.Slice);
        Page.HeaderText = _vm!.HeaderText;
        Page.HighlightStart = page.HighlightStart;
        Page.HighlightLength = page.HighlightLength;

        if (_vm.IsDraggingProgress is false)
            ProgressSlider.Value = page.Percent;
        UpdateRunningBands();
        PlayPageFlip();
    }

    private void PlayPageFlip()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(250));
        PageShift.BeginAnimation(TranslateTransform.XProperty, slide);
        Page.BeginAnimation(OpacityProperty, fade);
    }
}

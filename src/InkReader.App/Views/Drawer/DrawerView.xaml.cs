using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 抽屉壳视图：负责推入/推出动画、遮罩显隐与页签切换时的焦点/定位调度；
/// 五个页签内容已各自拆为独立 UserControl。
/// </summary>
public partial class DrawerView : UserControl
{
    private ShellViewModel? _vm;
    private bool _wasOpen;

    internal ListBox ChapterList => PanelToc.ChapterList;
    internal Button TocStickyHeader => PanelToc.TocStickyHeader;
    internal ListBox BookmarkList => PanelBm.BookmarkList;
    internal ListBox SearchList => PanelSearch.SearchList;
    internal TextBox SearchBox => PanelSearch.SearchBox;

    public DrawerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ShellViewModel);
    }

    private void Attach(ShellViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
            _vm.PropertyChanged -= OnShellPropertyChanged;
        _vm = vm;
        if (vm is not null)
            vm.PropertyChanged += OnShellPropertyChanged;
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.IsDrawerOpen):
                if (_vm.IsDrawerOpen) AnimateOpen();
                else AnimateClose();
                break;
            case nameof(ShellViewModel.IsSearchTab):
                if (_vm.IsSearchTab) PanelSearch.FocusSearchBox();
                break;
            case nameof(ShellViewModel.IsTocPanelVisible):
                if (_vm.IsTocPanelVisible) PanelToc.ScheduleScrollToCurrent();
                break;
        }
    }

    private ReaderView? Reader => Window.GetWindow(this)?.FindName("ReaderView") as ReaderView;

    private void AnimateOpen()
    {
        if (!_wasOpen)
        {
            _wasOpen = true;
            Scrim.Visibility = Visibility.Visible;
            Scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
            var slide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            DrawerTransform.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        Reader?.ShowChrome();
    }

    private void AnimateClose()
    {
        if (!_wasOpen) return;
        _wasOpen = false;
        Scrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));
        DrawerTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-330, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        t.Tick += (_, _) => { t.Stop(); if (!_wasOpen) Scrim.Visibility = Visibility.Collapsed; };
        t.Start();
        var reader = Reader;
        if (reader is null) return;
        reader.ShowChrome(ReaderView.ChromeWakeGrace);
        reader.FocusReader();
    }
}

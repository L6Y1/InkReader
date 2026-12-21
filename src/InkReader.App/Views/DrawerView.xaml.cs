using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 抽屉视图：目录、书签、搜索、朗读和设置五个页签的内容全部由视图模型驱动，
/// 这里只负责抽屉推入推出和遮罩淡入淡出的动画，以及把键盘焦点交还给阅读区。
/// 约束：只读写视图模型的属性、调用视图模型的命令，不引用数据层的类型。
/// </summary>
public partial class DrawerView : UserControl
{
    private ShellViewModel? _vm;
    private bool _wasOpen;

    public DrawerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as ShellViewModel);
        // 目录跟随当前章滚动到可见范围（列表已可见时，例如在抽屉里点选其它章）
        ChapterList.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.Count > 0 && ChapterList.IsVisible)
                ChapterList.ScrollIntoView(e.AddedItems[0]);
        };
    }

    private void Attach(ShellViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null) _vm.PropertyChanged -= OnShellPropertyChanged;
        _vm = vm;
        if (vm is not null) vm.PropertyChanged += OnShellPropertyChanged;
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
                if (_vm.IsSearchTab) FocusSearchBox();
                break;
            // 目录面板从 Collapsed 变为可见（打开抽屉进目录、或从其它页签切到目录）：
            // 面板隐藏期间当前章更新时 ScrollIntoView 不生效，等布局完成后补一次滚动
            case nameof(ShellViewModel.IsTocPanelVisible):
                if (_vm.IsTocPanelVisible) ScheduleScrollTocToCurrent();
                break;
        }
    }

    private void ScheduleScrollTocToCurrent()
    {
        // 低优先级排在数据绑定与布局之后执行，避免在面板尚未真正显示时滚动
        Dispatcher.BeginInvoke(new Action(ScrollTocToCurrent), DispatcherPriority.Loaded);
    }

    private void ScrollTocToCurrent()
    {
        if (!ChapterList.IsVisible) return;
        if (ChapterList.SelectedItem is not { } chapter) return;
        ChapterList.ScrollIntoView(chapter);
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
        reader.ShowChrome(ReaderView.ChromeWakeGrace);   // 关抽屉回到阅读态，边栏多留一会儿再收
        reader.FocusReader();
    }

    private void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
}

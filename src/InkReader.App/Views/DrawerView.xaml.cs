using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 抽屉视图：目录、书签、搜索、朗读和设置五个页签的内容全部由视图模型驱动，
/// 这里只负责抽屉推入推出和遮罩淡入淡出的动画、目录卷头吸顶与滚动定位，以及把键盘焦点交还给阅读区。
/// 约束：只读写视图模型的属性、调用视图模型的命令，不引用数据层的类型。
/// </summary>
public partial class DrawerView : UserControl
{
    private const double TocGroupHeight = 34;
    private const double TocChapterHeight = 38;
    private const int TocScrollMaxAttempts = 6;

    private ShellViewModel? _vm;
    private bool _wasOpen;
    private double[] _tocRowTops = [0];
    private double _tocDpiScale;
    private bool _tocLayoutDirty = true;
    private bool _stickyUpdateQueued;
    private double? _tocScrollTarget;
    private int _tocScrollAttempt;
    private object? _tocAlignItem;
    private double _tocAlignY;
    private readonly HashSet<TocGroupVm> _hookedGroups = [];

    public DrawerView()
    {
        InitializeComponent();
        ChapterList.ItemContainerStyleSelector = new TocItemStyleSelector
        {
            ChapterStyle = (Style)FindResource("TocRow"),
            GroupStyle = (Style)FindResource("TocGroupRow"),
        };
        ChapterList.SizeChanged += (_, _) => QueueStickyUpdate();
        DataContextChanged += (_, _) => Attach(DataContext as ShellViewModel);
        // 目录跟随当前章滚动到可见范围（列表已可见时，例如在抽屉里点选其它章）
        ChapterList.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.Count > 0 && e.AddedItems[0] is ChapterItemVm && ChapterList.IsVisible)
                ChapterList.ScrollIntoView(e.AddedItems[0]);
        };
        ChapterList.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler((_, _) => UpdateTocSticky()));
        ChapterList.PreviewMouseLeftButtonDown += OnTocPreviewMouseLeftButtonDown;
    }

    private ReaderViewModel? ReaderVm => _vm?.Reader;

    private void Attach(ShellViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnShellPropertyChanged;
            _vm.Reader.TocItems.CollectionChanged -= OnTocItemsChanged;
        }
        foreach (var group in _hookedGroups) group.PropertyChanged -= OnTocGroupPropertyChanged;
        _hookedGroups.Clear();
        _vm = vm;
        if (vm is not null)
        {
            vm.PropertyChanged += OnShellPropertyChanged;
            vm.Reader.TocItems.CollectionChanged += OnTocItemsChanged;
        }
        _tocLayoutDirty = true;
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
            // 面板隐藏期间当前章更新时滚动不会生效，等布局完成后补一次定位
            case nameof(ShellViewModel.IsTocPanelVisible):
                if (_vm.IsTocPanelVisible) ScheduleScrollTocToCurrent();
                break;
        }
    }

    private void OnTocItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _tocLayoutDirty = true;
        if (ReaderVm is { } reader) HookTocGroups(reader);
        QueueStickyUpdate();
    }

    private void HookTocGroups(ReaderViewModel reader)
    {
        foreach (var group in reader.TocGroups)
            if (_hookedGroups.Add(group))
                group.PropertyChanged += OnTocGroupPropertyChanged;
    }

    /// <summary>
    /// 收起某一卷后，把该卷卷头定位到视口底部：上方保留列表里排在它前面的章节 /
    /// 未展开卷卷头（最近的前一卷展开时由它的章节填满页面；前面还有收起的卷时，
    /// 它们依次排在 x 上方），再由吸顶兜住视口顶部所属卷。
    /// 等列表行移除与布局完成后再算目标偏移；不补任何留白行，前序内容不足一屏或
    /// 全部收起时目标夹在列表可滚动范围内（通常为 0），页面上下都不会出现空白。
    /// </summary>
    private void OnTocGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TocGroupVm.IsExpanded)) return;
        if (sender is not TocGroupVm group || group.IsExpanded) return;
        Dispatcher.BeginInvoke(new Action(() => PositionCollapsedGroupAtBottom(group)),
            DispatcherPriority.Loaded);
    }

    private void PositionCollapsedGroupAtBottom(TocGroupVm group)
    {
        if (group.IsExpanded || !ChapterList.IsVisible) return;
        var reader = ReaderVm;
        if (reader is null) return;
        var scroller = FindDescendant<ScrollViewer>(ChapterList);
        if (scroller is null) return;

        EnsureTocLayout(reader);
        int pos = reader.TocItems.IndexOf(group);
        if (pos < 0 || _tocRowTops.Length == 0) return;
        double viewport = scroller.ViewportHeight;
        if (double.IsNaN(viewport) || viewport <= 0) return;

        // 卷头底边对齐视口底边：offset = 卷头顶部 + 卷头高 − 视口高；
        // 夹在 [0, 列表总高 − 视口高] 内，不超出内容范围，也就不产生空白。
        double groupH = RoundTocHeight(TocGroupHeight);
        double total = _tocRowTops[^1];
        double maxOffset = Math.Max(0, total - viewport);
        double rawTarget = _tocRowTops[pos] + groupH - viewport;
        double target = Math.Clamp(rawTarget, 0, maxOffset);

        _tocScrollTarget = target;
        _tocScrollAttempt = 0;
        if (rawTarget > 0.5)
        {
            _tocAlignItem = group;
            _tocAlignY = TocViewportBottomInList(scroller) - groupH;
        }
        else
        {
            _tocAlignItem = null;
        }
        ApplyTocScrollTarget(scroller);
        QueueStickyUpdate();
    }

    private void QueueStickyUpdate()
    {
        if (_stickyUpdateQueued) return;
        _stickyUpdateQueued = true;
        // 等集合变更与布局完成后再重算吸顶卷头
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _stickyUpdateQueued = false;
            UpdateTocSticky();
        }), DispatcherPriority.Loaded);
    }

    private void ScheduleScrollTocToCurrent()
    {
        _tocScrollTarget = null;
        _tocScrollAttempt = 0;
        // 低优先级排在数据绑定与布局之后执行，避免在面板尚未真正显示时滚动
        Dispatcher.BeginInvoke(new Action(ScrollTocToCurrent), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 打开 / 切回目录：把当前章定位到吸顶卷头正下方（完整可见）；
    /// 当前章所在卷已收起时定位到该卷卷头。首屏已经完整容纳当前章时保持顶部不动。
    /// </summary>
    private void ScrollTocToCurrent()
    {
        if (!ChapterList.IsVisible) return;
        var reader = ReaderVm;
        if (reader is null) return;
        var scroller = FindDescendant<ScrollViewer>(ChapterList);
        if (scroller is null) return;

        int current = reader.Session.Current?.ChapterIndex ?? -1;
        if (current < 0 || current >= reader.Chapters.Count) return;

        EnsureTocLayout(reader);
        var items = reader.TocItems;
        var chapter = reader.Chapters[current];
        TocGroupVm? group = chapter.GroupIndex >= 0 && chapter.GroupIndex < reader.TocGroups.Count
            ? reader.TocGroups[chapter.GroupIndex]
            : null;

        if (group is not null && !group.IsExpanded)
        {
            int groupPos = items.IndexOf(group);
            if (groupPos >= 0) ScrollTocRowIntoView(scroller, groupPos, stickyHeight: 0, group);
        }
        else
        {
            int pos = items.IndexOf(chapter);
            if (pos >= 0)
            {
                ScrollTocRowIntoView(scroller, pos, stickyHeight: group is null ? 0 : RoundTocHeight(TocGroupHeight), chapter);
            }
            else if (group is not null)
            {
                int groupPos = items.IndexOf(group);
                if (groupPos >= 0) ScrollTocRowIntoView(scroller, groupPos, stickyHeight: 0, group);
            }
        }
        UpdateTocSticky();
    }

    private void ScrollTocRowIntoView(ScrollViewer scroller, int rowIndex, double stickyHeight, object item)
    {
        if (rowIndex < 0 || rowIndex + 1 >= _tocRowTops.Length) return;
        double top = _tocRowTops[rowIndex];
        double bottom = _tocRowTops[rowIndex + 1];
        double offset = scroller.VerticalOffset;
        double viewport = scroller.ViewportHeight;
        bool visible = top - offset >= stickyHeight - 0.5 && bottom - offset <= viewport + 0.5;
        if (visible)
        {
            _tocAlignItem = null;
            return;
        }

        _tocScrollTarget = Math.Max(0, top - stickyHeight);
        _tocScrollAttempt = 0;
        _tocAlignItem = item;
        _tocAlignY = stickyHeight;
        ApplyTocScrollTarget(scroller);
    }

    /// <summary>
    /// 虚拟化列表按像素滚动时，可滚动高度先按已实现的行估算，滚到未实现区域后才会被修正；
    /// 而且混合行高（卷头 34 / 章节 38）下未实现的卷头会按章节行高估算，实际落点会偏移几像素。
    /// 因此定位后等布局完成再核对：未到达目标偏移就重试；到达后再按对齐条目的真实容器位置
    /// 校正一次；目标超出可滚动范围时滚到末尾结束（最多 6 次）。
    /// </summary>
    private void ApplyTocScrollTarget(ScrollViewer scroller)
    {
        if (_tocScrollTarget is not { } target || !ChapterList.IsVisible)
        {
            _tocScrollTarget = null;
            _tocAlignItem = null;
            return;
        }
        double offset = scroller.VerticalOffset;
        double max = double.IsNaN(scroller.ScrollableHeight) ? 0 : Math.Max(0, scroller.ScrollableHeight);
        double wanted = Math.Clamp(target, 0, max);
        bool atWanted = Math.Abs(offset - wanted) < 0.5;
        bool clamped = target > max + 0.5;
        bool done = false;
        if (atWanted)
        {
            if (clamped)
            {
                done = _tocScrollAttempt >= TocScrollMaxAttempts;
            }
            else if (wanted <= 0.5)
            {
                // 已停在列表最顶（上方无未实现行引起的虚拟化漂移），避免高 DPI 下 ListBox 1px 内边距把 offset=0 推偏为 1
                done = true;
            }
            else if (_tocAlignItem is { } item
                     && ChapterList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row)
            {
                double delta = row.TranslatePoint(new Point(0, 0), ChapterList).Y - _tocAlignY;
                // 容器坐标含列表边框（约 1px）与像素取整误差，1px 以内视为已对齐
                if (Math.Abs(delta) > 1.0 && _tocScrollAttempt < TocScrollMaxAttempts)
                {
                    _tocScrollAttempt++;
                    _tocScrollTarget = target + delta;
                    scroller.ScrollToVerticalOffset(Math.Clamp(target + delta, 0, max));
                    ScheduleApplyTocScroll();
                    return;
                }
                done = true;
            }
            else
            {
                done = true;
            }
        }
        else if (_tocScrollAttempt >= TocScrollMaxAttempts)
        {
            done = true;
        }

        if (done)
        {
            _tocScrollTarget = null;
            _tocAlignItem = null;
            UpdateTocSticky();
            return;
        }
        _tocScrollAttempt++;
        scroller.ScrollToVerticalOffset(wanted);
        ScheduleApplyTocScroll();
    }

    private void ScheduleApplyTocScroll()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_tocScrollTarget is null || !ChapterList.IsVisible) return;
            if (FindDescendant<ScrollViewer>(ChapterList) is { } sv) ApplyTocScrollTarget(sv);
        }), DispatcherPriority.Loaded);
    }

    private double RoundTocHeight(double dip)
    {
        double scale = VisualTreeHelper.GetDpi(ChapterList).DpiScaleY;
        return scale > 0 ? Math.Round(dip * scale) / scale : dip;
    }

    private double TocViewportBottomInList(ScrollViewer scroller)
        => FindDescendant<ScrollContentPresenter>(scroller) is { } scp
            ? scp.TranslatePoint(new Point(0, scp.ActualHeight), ChapterList).Y
            : ChapterList.ActualHeight;

    private void EnsureTocLayout(ReaderViewModel reader)
    {
        var items = reader.TocItems;
        double scale = VisualTreeHelper.GetDpi(ChapterList).DpiScaleY;
        if (!_tocLayoutDirty && _tocRowTops.Length == items.Count + 1 && Math.Abs(_tocDpiScale - scale) < 0.001) return;
        double groupH = RoundTocHeight(TocGroupHeight);
        double chapterH = RoundTocHeight(TocChapterHeight);
        var tops = new double[items.Count + 1];
        double y = 0;
        for (int i = 0; i < items.Count; i++)
        {
            tops[i] = y;
            y += items[i] switch
            {
                TocGroupVm => groupH,
                _ => chapterH,
            };
        }
        tops[items.Count] = y;
        _tocRowTops = tops;
        _tocDpiScale = scale;
        _tocLayoutDirty = false;
    }

    /// <summary>
    /// 吸顶卷头：视口顶部落在某卷章节内（或真实卷头已滚上去一部分）时显示该卷卷头；
    /// 真实卷头正好在视口顶部时隐藏吸顶层，由真实卷头接管。
    /// </summary>
    private void UpdateTocSticky()
    {
        var reader = ReaderVm;
        if (reader is null || !ChapterList.IsVisible)
        {
            HideStickyHeader();
            return;
        }
        var scroller = FindDescendant<ScrollViewer>(ChapterList);
        if (scroller is null)
        {
            HideStickyHeader();
            return;
        }
        HookTocGroups(reader);
        EnsureTocLayout(reader);
        var items = reader.TocItems;
        if (items.Count == 0)
        {
            HideStickyHeader();
            return;
        }

        double offset = scroller.VerticalOffset;
        int index = FindTopTocIndex(reader, items, offset);
        TocGroupVm? group = null;
        if (items[index] is TocGroupVm header)
        {
            // 用真实容器位置判断卷头是否已滚进吸顶区：恰好贴顶时隐藏吸顶层，由真实卷头接管
            double headerY = ContainerTop(header) ?? (offset - _tocRowTops[index]);
            if (headerY < -0.5) group = header;
        }
        else if (items[index] is ChapterItemVm chapter && chapter.GroupIndex >= 0
                 && chapter.GroupIndex < reader.TocGroups.Count)
        {
            group = reader.TocGroups[chapter.GroupIndex];
        }

        if (group is null)
        {
            HideStickyHeader();
            return;
        }
        if (!ReferenceEquals(TocStickyHeader.Content, group))
            TocStickyHeader.Content = group;
        // 真实卷头还在视口内时，吸顶层只是盖在它上面的视觉副本，不让它再占一个 Tab 位
        TocStickyHeader.IsTabStop = !IsRealHeaderInView(reader, group, scroller);
        TocStickyHeader.Visibility = Visibility.Visible;
    }

    private bool IsRealHeaderInView(ReaderViewModel reader, TocGroupVm group, ScrollViewer scroller)
    {
        if (reader.TocItems.IndexOf(group) < 0) return false;
        if (ChapterList.ItemContainerGenerator.ContainerFromItem(group) is not ListBoxItem row) return false;
        var pos = row.TranslatePoint(new Point(0, 0), ChapterList);
        return pos.Y + row.ActualHeight > 0.5 && pos.Y < scroller.ViewportHeight - 0.5;
    }

    private void HideStickyHeader()
    {
        if (TocStickyHeader.Visibility != Visibility.Collapsed)
            TocStickyHeader.Visibility = Visibility.Collapsed;
        if (TocStickyHeader.Content is not null)
            TocStickyHeader.Content = null;
    }

    /// <summary>
    /// 视口顶部所在条目：优先用已实现容器的真实位置（虚拟化估算可能让累计行高与实际差几像素），
    /// 再从逻辑估算下标附近向两侧找覆盖视口顶部的行；找不到时退回逻辑下标。
    /// </summary>
    private int FindTopTocIndex(ReaderViewModel reader, System.Collections.IList items, double offset)
    {
        int count = items.Count;
        int guess = TopRowIndex(count, offset);
        for (int d = 0; d <= 6; d++)
        {
            if (CoveringTop(guess - d)) return guess - d;
            if (d > 0 && CoveringTop(guess + d)) return guess + d;
        }
        return guess;

        bool CoveringTop(int i)
        {
            if (i < 0 || i >= count) return false;
            if (ChapterList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem row) return false;
            double h = row.ActualHeight > 0 ? row.ActualHeight : (items[i] is TocGroupVm ? TocGroupHeight : TocChapterHeight);
            return ContainerTop(row) is { } y && y <= 1.5 && y + h > 1.5;
        }
    }

    private double? ContainerTop(object item)
        => ChapterList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row
            ? row.TranslatePoint(new Point(0, 0), ChapterList).Y
            : null;

    private int TopRowIndex(int count, double offset)
    {
        int lo = 0, hi = count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_tocRowTops[mid] <= offset + 0.01) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>
    /// 点击列表内卷头：直接切换该组折叠并吃掉按下事件，避免列表把卷头行选为当前项。
    /// 键盘触发的点击走按钮命令，不经过这里。
    /// </summary>
    private void OnTocPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var button = FindAncestor<Button>(source, ChapterList);
        if (button?.DataContext is not TocGroupVm group) return;
        var reader = ReaderVm;
        if (reader is null) return;
        reader.ToggleTocGroupCommand.Execute(group);
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? node, DependencyObject? boundary = null)
        where T : DependencyObject
    {
        while (node is not null && !ReferenceEquals(node, boundary))
        {
            if (node is T match) return match;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) return hit;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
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

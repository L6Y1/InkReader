using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views.Drawer;

/// <summary>
/// 抽屉 · 目录页签：混合行高列表（卷头 34 / 章节 38）、卷头吸顶、折叠定位与像素滚动校正。
/// </summary>
public partial class TocPanelView : UserControl
{
    private const double TocGroupHeight = 34;
    private const double TocChapterHeight = 38;
    private const int TocScrollMaxAttempts = 6;

    private ReaderViewModel? _reader;
    private double[] _tocRowTops = [0];
    private double _tocDpiScale;
    private bool _tocLayoutDirty = true;
    private bool _stickyUpdateQueued;
    private double? _tocScrollTarget;
    private int _tocScrollAttempt;
    private object? _tocAlignItem;
    private double _tocAlignY;
    private readonly HashSet<TocGroupVm> _hookedGroups = [];

    public TocPanelView()
    {
        InitializeComponent();
        ChapterList.ItemContainerStyleSelector = new TocItemStyleSelector
        {
            ChapterStyle = (Style)FindResource("TocRow"),
            GroupStyle = (Style)FindResource("TocGroupRow"),
        };
        ChapterList.SizeChanged += (_, _) => QueueStickyUpdate();
        DataContextChanged += (_, _) => Attach(DataContext as ReaderViewModel);
        ChapterList.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.Count > 0 && e.AddedItems[0] is ChapterItemVm && ChapterList.IsVisible)
                ChapterList.ScrollIntoView(e.AddedItems[0]);
        };
        ChapterList.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler((_, _) => UpdateTocSticky()));
        ChapterList.PreviewMouseLeftButtonDown += OnTocPreviewMouseLeftButtonDown;
    }

    private void Attach(ReaderViewModel? reader)
    {
        if (ReferenceEquals(reader, _reader)) return;
        if (_reader is not null)
            _reader.TocItems.CollectionChanged -= OnTocItemsChanged;
        foreach (var group in _hookedGroups)
            group.PropertyChanged -= OnTocGroupPropertyChanged;
        _hookedGroups.Clear();
        _reader = reader;
        if (reader is not null)
            reader.TocItems.CollectionChanged += OnTocItemsChanged;
        _tocLayoutDirty = true;
    }

    internal void ScheduleScrollToCurrent()
    {
        _tocScrollTarget = null;
        _tocScrollAttempt = 0;
        Dispatcher.BeginInvoke(new Action(ScrollTocToCurrent), DispatcherPriority.Loaded);
    }

    private void OnTocItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _tocLayoutDirty = true;
        if (_reader is { } reader) HookTocGroups(reader);
        QueueStickyUpdate();
    }

    private void HookTocGroups(ReaderViewModel reader)
    {
        foreach (var group in reader.TocGroups)
            if (_hookedGroups.Add(group))
                group.PropertyChanged += OnTocGroupPropertyChanged;
    }

    private void OnTocGroupPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TocGroupVm.IsExpanded)) return;
        if (sender is not TocGroupVm group || group.IsExpanded) return;
        if (!ChapterList.IsVisible) return;
        var reader = _reader;
        if (reader is null) return;
        Dispatcher.BeginInvoke(new Action(() => AlignCollapsedGroupToBottom(reader, group)),
            DispatcherPriority.Loaded);
    }

    private void AlignCollapsedGroupToBottom(ReaderViewModel reader, TocGroupVm group)
    {
        if (!ChapterList.IsVisible || group.IsExpanded) return;
        var scroller = FindDescendant<ScrollViewer>(ChapterList);
        if (scroller is null) return;
        int groupIndex = reader.TocItems.IndexOf(group);
        if (groupIndex < 0) return;

        EnsureTocLayout(reader);
        double viewportBottom = TocViewportBottomInList(scroller);
        double max = Math.Max(0, _tocRowTops[^1] - scroller.ViewportHeight);
        double target = Math.Clamp(_tocRowTops[groupIndex + 1] - viewportBottom, 0, max);
        double groupHeight = _tocRowTops[groupIndex + 1] - _tocRowTops[groupIndex];
        _tocScrollTarget = target;
        _tocScrollAttempt = 0;
        _tocAlignItem = target > 0.5 && target < max - 0.5 ? group : null;
        _tocAlignY = viewportBottom - groupHeight;
        if (Math.Abs(scroller.VerticalOffset - target) > 0.5)
        {
            scroller.ScrollToVerticalOffset(target);
        }
        else if (_tocAlignItem is null)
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
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _stickyUpdateQueued = false;
            UpdateTocSticky();
        }), DispatcherPriority.Loaded);
    }

    private void ScrollTocToCurrent()
    {
        if (!ChapterList.IsVisible) return;
        var reader = _reader;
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
            y += items[i] is TocGroupVm ? groupH : chapterH;
        }
        tops[items.Count] = y;
        _tocRowTops = tops;
        _tocDpiScale = scale;
        _tocLayoutDirty = false;
    }

    private void UpdateTocSticky()
    {
        var reader = _reader;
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
        int index = FindTopTocIndex(items, offset);
        TocGroupVm? group = null;
        if (items[index] is TocGroupVm header)
        {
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

    private int FindTopTocIndex(System.Collections.IList items, double offset)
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

    private void OnTocPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var button = FindAncestor<Button>(source, ChapterList);
        if (button?.DataContext is not TocGroupVm group) return;
        _reader?.ToggleTocGroupCommand.Execute(group);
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
}

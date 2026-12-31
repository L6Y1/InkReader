using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 书架视图：切换条漫游焦点与动态主题联动；
/// 浮层联动/键盘/聚焦回退在 ShelfView.Popups.cs，弹出位置计算在 ShelfView.Placement.cs，
/// 批量选择与拖放在 ShelfView.BookBatch.cs / ShelfView.BookDrag.cs。
/// </summary>
public partial class ShelfView : UserControl
{
    private Button? _moreShelvesButton;
    private long? _moreShelvesFocusShelfId;
    private bool _moreShelvesReturnToCurrent;
    private FrameworkElement? _menuAnchor;
    private FrameworkElement? _shelfMenuAnchor;
    private Window? _hostWindow;
    private bool _hooked;

    private readonly record struct RightClickPlacement(
        Point MouseScreen, Point TargetScreen, double DpiScaleX, double DpiScaleY);

    private RightClickPlacement? _bookMenuPlacement;
    private RightClickPlacement? _shelfMenuPlacement;

    internal FrameworkElement? LastBookMenuOpenTarget { get; private set; }

    // 转发拆分后的子控件命名元素，保持探针与内部引用契约不变
    internal Border BookBatchBar => BookBatchBarHost.Bar;
    internal Button BookBatchSelectAll => BookBatchBarHost.SelectAllButton;
    internal Button BookBatchCopy => BookBatchBarHost.CopyButton;
    internal Button BookBatchRemove => BookBatchBarHost.RemoveButton;
    internal Button BookBatchDelete => BookBatchBarHost.DeleteButton;
    internal Button BookBatchCancel => BookBatchBarHost.CancelButton;

    internal Grid ShelfNameDialogOverlay => ShelfNameDialogHost.DialogOverlay;
    internal Border ShelfNameDialogCard => ShelfNameDialogHost.DialogCard;
    internal TextBox ShelfNameInput => ShelfNameDialogHost.NameInput;
    internal Button ShelfNameCancel => ShelfNameDialogHost.CancelButton;
    internal Button ShelfNameConfirm => ShelfNameDialogHost.ConfirmButton;

    internal TextBlock MoreShelvesTitle => MoreShelvesContent.MoreShelvesTitle;
    internal TextBox MoreShelfSearch => MoreShelvesContent.MoreShelfSearch;
    internal ScrollViewer MoreShelfScroll => MoreShelvesContent.MoreShelfScroll;
    internal ItemsControl MoreShelfList => MoreShelvesContent.MoreShelfList;
    internal Button MoreShelvesBatchCancel => MoreShelvesContent.MoreShelvesBatchCancel;
    internal Button MoreShelvesBatchDelete => MoreShelvesContent.MoreShelvesBatchDelete;

    internal ItemsControl CopyTargetList => CopyTargetContent.CopyTargetList;
    internal Button CopyTargetNew => CopyTargetContent.CopyTargetNew;
    internal Button CopyTargetCancel => CopyTargetContent.CopyTargetCancel;
    internal Button CopyTargetOk => CopyTargetContent.CopyTargetOk;

    public ShelfView()
    {
        InitializeComponent();
        BookMenuPopup.Opened += (_, _) => LastBookMenuOpenTarget = BookMenuPopup.PlacementTarget as FrameworkElement;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PreviewKeyDown += OnPreviewKeyDown;
        BookGrid.AddHandler(UIElement.PreviewMouseRightButtonDownEvent,
            new MouseButtonEventHandler(OnBookCardRightClick));
        BookGrid.AddHandler(UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnBookCardKeyDown));
        CopyTargetPopup.PlacementTarget = BookBatchBarHost.CopyButton;
        SortPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnSortPopupKeyDown));
        BookMenuPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnBookMenuKeyDown));
        BookSubmenuPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnBookSubmenuKeyDown));
        MoreShelfSearch.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMoreShelfSearchKeyDown));
        MoreShelvesPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMoreShelfItemKeyDown));
        MoreShelvesPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMoreShelvesPopupKeyDown));
        MoreShelvesContent.ItemRightClicked += (btn, tab, pos) => OpenShelfMenuFromTab(btn, tab, pos);
        InitBookBatch();
    }

    private ShelfViewModel Vm => (ShelfViewModel)DataContext;

    private void OnTopBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && IsInteractiveInTopBar(src)) return;
        Services.WindowChromeHelper.BeginDragOrToggleMaximize(this, e);
    }

    private static bool IsInteractiveInTopBar(DependencyObject source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is ButtonBase or TextBox) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hooked || DataContext is not ShelfViewModel vm) return;
        _hooked = true;
        vm.FocusRequested += OnFocusRequested;
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.ShelfTabs.CollectionChanged += OnShelfTabsChanged;
        ShelfTabBar.SizeChanged += OnShelfTabBarSizeChanged;
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow is not null)
        {
            _hostWindow.Deactivated += OnHostWindowDismissTrigger;
            _hostWindow.LocationChanged += OnHostWindowDismissTrigger;
            _hostWindow.StateChanged += OnHostWindowDismissTrigger;
            _hostWindow.SizeChanged += OnHostWindowSizeChanged;
        }
        RenderShelfTabs();
        SortButton.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnSortTriggerKeyDown));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_hooked || DataContext is not ShelfViewModel vm) return;
        _hooked = false;
        vm.FocusRequested -= OnFocusRequested;
        vm.PropertyChanged -= OnVmPropertyChanged;
        vm.ShelfTabs.CollectionChanged -= OnShelfTabsChanged;
        ShelfTabBar.SizeChanged -= OnShelfTabBarSizeChanged;
        if (_hostWindow is not null)
        {
            _hostWindow.Deactivated -= OnHostWindowDismissTrigger;
            _hostWindow.LocationChanged -= OnHostWindowDismissTrigger;
            _hostWindow.StateChanged -= OnHostWindowDismissTrigger;
            _hostWindow.SizeChanged -= OnHostWindowSizeChanged;
            _hostWindow = null;
        }
    }

    private void OnHostWindowDismissTrigger(object? sender, EventArgs e) => ClosePopupsIfOpen();
    private void OnHostWindowSizeChanged(object sender, SizeChangedEventArgs e) => ClosePopupsIfOpen();

    private void ClosePopupsIfOpen()
    {
        if (DataContext is ShelfViewModel { IsAnyPopupOpen: true } vm)
            vm.ClosePopupsCommand.Execute(null);
    }

    internal void ShowProbeBooks(System.Collections.IEnumerable items, string countText)
    {
        BookGrid.ItemsSource = items;
        ShelfCount.Text = countText;
    }

    internal void OpenBookMenuForProbe(Button card, ShelfItemVm vm, Point? clickInCard = null)
        => OpenBookMenu(card, vm, clickInCard);

    private static Point? PopupScreenTopLeft(Popup popup)
    {
        if (popup.Child is not DependencyObject child) return null;
        DependencyObject node = child;
        while (VisualTreeHelper.GetParent(node) is { } parent)
            node = parent;
        return node is Visual v ? v.PointToScreen(new Point(0, 0)) : null;
    }

    internal Point? BookMenuScreenTopLeft() => PopupScreenTopLeft(BookMenuPopup);
    internal Point? ShelfMenuScreenTopLeft() => PopupScreenTopLeft(ShelfMenuPopup);
    internal Point? MoreShelvesScreenTopLeft() => PopupScreenTopLeft(MoreShelvesPopup);
    internal void CaptureRightClickForProbe(Point shelfPanelPoint) => HandleCaptureRightClick(shelfPanelPoint);
    internal void OpenMoreShelvesForProbe() => OpenMoreShelves();

    internal void RestoreBooks()
    {
        ShelfCount.SetBinding(TextBlock.TextProperty, new Binding(nameof(ShelfViewModel.ShelfCountText)));
        BookGrid.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(ShelfViewModel.Books)));
    }

    // ---- 书架切换条（漫游焦点） ----

    private void OnShelfTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RenderShelfTabs();

    private void OnShelfTabBarSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
            RenderShelfTabs();
    }

    private void OnShelfScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalOffset != 0 && sender is ScrollViewer scroll)
            scroll.ScrollToHorizontalOffset(0);
    }

    private void OnShelfPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;
        if (Vm.IsAnyPopupOpen) return;
        e.Handled = true;
        int delta = e.Delta > 0 ? (int)ShelfViewModel.CardWidthStep : -(int)ShelfViewModel.CardWidthStep;
        Vm.AdjustCardWidthCommand.Execute(delta);
    }

    private double MeasureTabWidth(ShelfTabVm tab)
    {
        var probe = new Button
        {
            Style = (Style)FindResource("ShelfTabButton"),
            Content = new TextBlock
            {
                Text = tab.Name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 208,
            },
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    private void RenderShelfTabs()
    {
        var tabs = Vm.ShelfTabs.ToList();
        ShelfTabStrip.Children.Clear();
        _moreShelvesButton = null;

        const double gap = 6;
        double barWidth = ShelfTabBar.ActualWidth;
        double reserved = 18 + (NewShelfButton.ActualWidth > 0 ? NewShelfButton.ActualWidth : 96);
        double available = Math.Max(0, barWidth - reserved);
        ShelfTabStrip.MaxWidth = available;
        var widths = tabs.Select(MeasureTabWidth).ToList();
        double tabsWidth = widths.Sum() + gap * tabs.Count;
        double manageWidth = MeasureMoreShelvesButtonWidth(null);

        List<ShelfTabVm> shown;
        List<ShelfTabVm> hidden;
        if (barWidth > 0 && tabsWidth + manageWidth > available)
        {
            double budget = available - MeasureMoreShelvesButtonWidth(Math.Max(99, tabs.Count - 1));
            double used = 0;
            int k = 0;
            for (int i = 0; i < tabs.Count; i++)
            {
                double add = widths[i] + gap;
                if (k > 0 && used + add > budget) break;
                used += add;
                k++;
            }
            k = Math.Max(1, k);
            if (k >= tabs.Count)
            {
                shown = tabs;
                hidden = [];
            }
            else
            {
                shown = tabs.Take(k).ToList();
                if (Vm.CurrentShelfId is { } curId && k >= 2 && curId != shown[0].Id
                    && tabs.FirstOrDefault(t => t.Id == curId) is { } cur
                    && !shown.Any(t => t.Id == curId))
                {
                    shown[k - 1] = cur;
                }
                var visibleIds = shown.Select(t => t.Id).ToHashSet();
                hidden = tabs.Where(t => !visibleIds.Contains(t.Id)).ToList();
            }
        }
        else
        {
            shown = tabs;
            hidden = [];
        }

        foreach (var tab in shown)
            ShelfTabStrip.Children.Add(CreateTabButton(tab));

        _moreShelvesButton = CreateMoreShelvesButton(hidden.Count > 0 ? hidden.Count : null);
        ShelfTabStrip.Children.Add(_moreShelvesButton);
        if (Vm.IsMoreShelvesOpen)
            MoreShelvesPopup.PlacementTarget = _moreShelvesButton;
    }

    private Button CreateTabButton(ShelfTabVm tab)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ShelfTabButton"),
            Margin = new Thickness(0, 0, 6, 0),
            DataContext = tab,
            Tag = tab.Id,
            ToolTip = tab.Name,
            Command = Vm.SelectShelfTabCommand,
            CommandParameter = tab,
        };
        button.Content = new TextBlock
        {
            Text = tab.Name,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 208,
        };
        button.SetBinding(AutomationProperties.NameProperty,
            new Binding(nameof(ShelfTabVm.AutomationName)) { Source = tab });
        button.PreviewMouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            OpenShelfMenuFromTab(button, tab, e.GetPosition(button));
        };
        button.PreviewKeyDown += (_, e) => OnTabKeyDown(e, tab);
        RegisterDropTarget(button);
        return button;
    }

    private double MeasureMoreShelvesButtonWidth(int? hiddenCount)
    {
        var probe = CreateMoreShelvesButton(hiddenCount);
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width + probe.Margin.Left + probe.Margin.Right;
    }

    private Button CreateMoreShelvesButton(int? hiddenCount)
    {
        bool collapsed = hiddenCount.HasValue;
        var button = new Button
        {
            Style = (Style)FindResource("ShelfMoreButton"),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = collapsed ? $"更多书架（还有 {hiddenCount} 个）" : "管理书架",
        };
        button.Click += OnMoreShelvesButtonClick;
        AutomationProperties.SetName(button, collapsed
            ? $"更多书架，还有 {hiddenCount} 个"
            : "管理书架（全部自定义书架，可批量删除）");
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var moreIcon = new Path
        {
            Style = (Style)FindResource("IconPath"),
            Width = 14,
            Height = 14,
            Data = (Geometry)FindResource("Ico.More"),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(0, 0, 5, 0),
        };
        moreIcon.SetResourceReference(Shape.StrokeProperty, "Ink.Text2");
        content.Children.Add(moreIcon);
        content.Children.Add(new TextBlock
        {
            Text = collapsed ? "更多" : "管理书架",
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (collapsed)
        {
            var countText = new TextBlock
            {
                Text = hiddenCount!.Value.ToString(),
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            countText.SetResourceReference(TextBlock.ForegroundProperty, "Ink.Text2");
            var badge = new Border
            {
                Style = (Style)FindResource("ShelfMoreCountBorder"),
                Margin = new Thickness(5, 0, 0, 0),
                Child = countText,
            };
            content.Children.Add(badge);
        }
        button.Content = content;
        RegisterDropTarget(button, isCollapsedEntry: true);
        return button;
    }

    private Button? FindTabButton(long? shelfId)
        => ShelfTabStrip.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, shelfId));
}

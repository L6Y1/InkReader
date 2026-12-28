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
/// 书架视图：切换条漫游焦点、排序弹层、管理菜单、书籍归属二级菜单、命名对话框、轻遮罩与焦点回退。
/// 这里只做视觉与交互，全部业务状态由 <see cref="ShelfViewModel"/> 驱动。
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
    /// <summary>右键菜单定位快照：鼠标与 PlacementTarget 的屏幕坐标（设备像素），及 DPI 缩放。</summary>
    private readonly record struct RightClickPlacement(
        Point MouseScreen, Point TargetScreen, double DpiScaleX, double DpiScaleY);

    /// <summary>右键打开书籍菜单时的定位快照；键盘打开为 null，回退到锚定卡片旁。</summary>
    private RightClickPlacement? _bookMenuPlacement;
    /// <summary>右键打开书架管理菜单时的定位快照；左键 / 键盘打开为 null，回退到按钮下方。</summary>
    private RightClickPlacement? _shelfMenuPlacement;

    /// <summary>走查探针：Popup.Opened 那一刻的 PlacementTarget，用于守卫「先设目标再打开」的时序。</summary>
    internal FrameworkElement? LastBookMenuOpenTarget { get; private set; }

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
        SortPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnSortPopupKeyDown));
        BookMenuPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnBookMenuKeyDown));
        BookSubmenuPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnBookSubmenuKeyDown));
        MoreShelfSearch.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMoreShelfSearchKeyDown));
        MoreShelvesPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMoreShelfItemKeyDown));
        MoreShelvesPopup.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnMoreShelvesPopupKeyDown));
        ShelfNameDialogCard.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnDialogKeyDown));
        InitBookBatch();
    }

    private ShelfViewModel Vm => (ShelfViewModel)DataContext;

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

    /// <summary>走查探针：用固定的一组书替换书架网格的内容，并写入分区头的数量。</summary>
    internal void ShowProbeBooks(System.Collections.IEnumerable items, string countText)
    {
        BookGrid.ItemsSource = items;
        ShelfCount.Text = countText;
    }

    /// <summary>走查探针：按右键书卡的同一路径打开书籍菜单，用于核对弹出位置；clickInCard 为卡片坐标系的点击位置（null 模拟键盘打开）。</summary>
    internal void OpenBookMenuForProbe(Button card, ShelfItemVm vm, Point? clickInCard = null) => OpenBookMenu(card, vm, clickInCard);

    /// <summary>走查探针：指定 Popup 左上角的实际屏幕坐标（Popup 是独立视觉根，取 PopupRoot 的屏幕位置）。</summary>
    private static Point? PopupScreenTopLeft(Popup popup)
    {
        if (popup.Child is not DependencyObject child) return null;
        DependencyObject node = child;
        while (VisualTreeHelper.GetParent(node) is { } parent)
            node = parent;
        return node is Visual v ? v.PointToScreen(new Point(0, 0)) : null;
    }

    /// <summary>走查探针：书籍菜单左上角的实际屏幕坐标。</summary>
    internal Point? BookMenuScreenTopLeft() => PopupScreenTopLeft(BookMenuPopup);

    /// <summary>走查探针：书架管理菜单左上角的实际屏幕坐标。</summary>
    internal Point? ShelfMenuScreenTopLeft() => PopupScreenTopLeft(ShelfMenuPopup);

    /// <summary>走查探针：「更多」弹层左上角的实际屏幕坐标。</summary>
    internal Point? MoreShelvesScreenTopLeft() => PopupScreenTopLeft(MoreShelvesPopup);

    /// <summary>走查探针：用指定坐标模拟轻遮罩上的右键，避免合成事件缺少鼠标坐标。</summary>
    internal void CaptureRightClickForProbe(Point shelfPanelPoint) => HandleCaptureRightClick(shelfPanelPoint);

    /// <summary>走查探针：按「更多」按钮的同一路径打开弹层。</summary>
    internal void OpenMoreShelvesForProbe() => OpenMoreShelves();

    /// <summary>走查探针：把书架网格重新接到视图模型的 Books 上。</summary>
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

    /// <summary>书架页禁止横向滚动：任何焦点或布局触发的水平偏移都立即归零，避免标题行左移贴边。</summary>
    private void OnShelfScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalOffset != 0 && sender is ScrollViewer scroll)
            scroll.ScrollToHorizontalOffset(0);
    }

    /// <summary>测量标签真实宽度（含内边距、描边与省略号上限），供单行容量计算使用。</summary>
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

    /// <summary>
    /// 单行定高切换条：所有标签与「管理书架 / 更多 (N)」入口常驻同一行；
    /// 按真实宽度装前缀标签，放不下时切换入口为「更多 (N)」并折叠剩余标签；
    /// 「全部书籍」恒定可见，当前书架若落在折叠区则替换最后一个可见自定义标签。
    /// </summary>
    private void RenderShelfTabs()
    {
        var tabs = Vm.ShelfTabs.ToList();
        ShelfTabStrip.Children.Clear();
        _moreShelvesButton = null;

        const double gap = 6;
        double barWidth = ShelfTabBar.ActualWidth;
        double reserved = 18 + (NewShelfButton.ActualWidth > 0 ? NewShelfButton.ActualWidth : 96);
        // 限制标签条 DesiredWidth 不超过列 0 可用宽度，防止撑大 ShelfBody 导致 ScrollViewer 水平溢出
        double available = Math.Max(0, barWidth - reserved);
        ShelfTabStrip.MaxWidth = available;
        var widths = tabs.Select(MeasureTabWidth).ToList();
        // 每个标签与末尾入口均带 6px 右间距
        double tabsWidth = widths.Sum() + gap * tabs.Count;
        double manageWidth = MeasureMoreShelvesButtonWidth(null);

        List<ShelfTabVm> shown;
        List<ShelfTabVm> hidden;
        if (barWidth > 0 && tabsWidth + manageWidth > available)
        {
            // 按可能的最大计数预留「更多 (N)」宽度，避免计数位数增长后溢出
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

        // 入口常驻：无折叠时显示「管理书架」，有折叠时显示「更多 (N)」，均打开同一弹层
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

    /// <summary>测量常驻入口在指定模式下的真实宽度（含外边距），供单行容量计算使用。</summary>
    private double MeasureMoreShelvesButtonWidth(int? hiddenCount)
    {
        var probe = CreateMoreShelvesButton(hiddenCount);
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width + probe.Margin.Left + probe.Margin.Right;
    }

    /// <summary>
    /// 创建常驻「管理书架 / 更多 (N)」入口。hiddenCount 为 null 时显示「管理书架」，
    /// 否则显示「更多」与折叠计数；两者共用 OnMoreShelvesButtonClick → OpenMoreShelves 定位路径。
    /// </summary>
    private Button CreateMoreShelvesButton(int? hiddenCount)
    {
        bool collapsed = hiddenCount.HasValue;
        var button = new Button
        {
            Style = (Style)FindResource("ShelfMoreButton"),
            Margin = new Thickness(0, 0, 6, 0),
            // 走 OpenMoreShelves 统一设置 PlacementTarget 与弹层高度，
            // 不能直接绑定 ToggleMoreShelvesCommand，否则定位参数不会初始化。
            ToolTip = collapsed ? $"更多书架（还有 {hiddenCount} 个）" : "管理书架",
        };
        button.Click += OnMoreShelvesButtonClick;
        AutomationProperties.SetName(button, collapsed
            ? $"更多书架，还有 {hiddenCount} 个"
            : "管理书架（全部自定义书架，可批量删除）");
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Path
        {
            Style = (Style)FindResource("IconPath"),
            Width = 14,
            Height = 14,
            Data = (Geometry)FindResource("Ico.More"),
            Stroke = (Brush)FindResource("Ink.Text2"),
            StrokeThickness = 2.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(0, 0, 5, 0),
        });
        content.Children.Add(new TextBlock
        {
            Text = collapsed ? "更多" : "管理书架",
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (collapsed)
        {
            var badge = new Border
            {
                Style = (Style)FindResource("ShelfMoreCountBorder"),
                Margin = new Thickness(5, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = hiddenCount!.Value.ToString(),
                    FontSize = 10.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("Ink.Text2"),
                },
            };
            content.Children.Add(badge);
        }
        button.Content = content;
        RegisterDropTarget(button, isCollapsedEntry: true);
        return button;
    }

    private Button? FindTabButton(long? shelfId)
        => ShelfTabStrip.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, shelfId));

    private void OnTabKeyDown(KeyEventArgs e, ShelfTabVm tab)
    {
        var tabs = Vm.ShelfTabs.ToList();
        int index = tabs.IndexOf(tab);
        if (index < 0) return;

        if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Home || e.Key == Key.End)
        {
            e.Handled = true;
            int next = e.Key switch
            {
                Key.Left => (index - 1 + tabs.Count) % tabs.Count,
                Key.Right => (index + 1) % tabs.Count,
                Key.Home => 0,
                _ => tabs.Count - 1,
            };
            var target = tabs[next];
            if (FindTabButton(target.Id) is not null)
                _ = Vm.SelectShelfAsync(target.Id);
            else
                OpenMoreShelves(focusShelfId: target.Id, returnFocusToCurrent: true);
        }
        else if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
        {
            e.Handled = true;
            OpenShelfMenuFromTab(e.Source as Button ?? FindTabButton(tab.Id), tab);
        }
    }

    /// <summary>「更多」按钮的真实点击入口：统一初始化 PlacementTarget 与弹层高度后再打开。</summary>
    private void OnMoreShelvesButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenMoreShelves();
    }

    private void OpenMoreShelves(long? focusShelfId = null, bool returnFocusToCurrent = false)
    {
        if (_moreShelvesButton is null || !_moreShelvesButton.IsVisible) return;
        _moreShelvesFocusShelfId = focusShelfId;
        _moreShelvesReturnToCurrent = returnFocusToCurrent;
        // 弹层固定 232×320，超出部分由内部滚动条承载；与所有浮层一致：先设 PlacementTarget，
        // 再让 IsMoreShelvesOpen 触发 IsOpen 绑定。
        MoreShelvesPopup.PlacementTarget = _moreShelvesButton;
        Vm.ToggleMoreShelvesCommand.Execute(null);
    }

    private List<Button> GetMoreShelfButtons()
        => Containers(MoreShelfList.ItemContainerGenerator)
            .Select(c => FindVisualChild<Button>(c))
            .Where(b => b is not null).Cast<Button>().ToList();

    private void OnMoreShelfSearchKeyDown(object sender, KeyEventArgs e)
    {
        var items = GetMoreShelfButtons();
        if (items.Count == 0) return;
        if (e.Key == Key.Down || e.Key == Key.Enter)
        {
            e.Handled = true;
            items[0].Focus();
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
            (Keyboard.Modifiers == ModifierKeys.Shift ? items[^1] : items[0]).Focus();
        }
    }

    /// <summary>「更多」弹层列表项点击：批量模式下切换勾选，否则切换当前书架。</summary>
    private void OnMoreShelfItemClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: ShelfTabVm tab })
        {
            if (Vm.IsMoreShelvesBatchMode)
                Vm.ToggleBatchSelectionCommand.Execute(tab);
            else
                Vm.SelectShelfTabCommand.Execute(tab);
        }
    }

    private void OnMoreShelfItemKeyDown(object sender, KeyEventArgs e)
    {
        var items = GetMoreShelfButtons();
        int index = items.FindIndex(b => b.IsKeyboardFocused);
        if (index < 0) return;
        if (Vm.IsMoreShelvesBatchMode && (e.Key == Key.Enter || e.Key == Key.Space))
        {
            e.Handled = true;
            if (items[index].DataContext is ShelfTabVm tab)
                Vm.ToggleBatchSelectionCommand.Execute(tab);
            return;
        }
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
        {
            e.Handled = true;
            int next = e.Key switch
            {
                Key.Home => 0,
                Key.End => items.Count - 1,
                Key.Down => (index + 1) % items.Count,
                _ => (index - 1 + items.Count) % items.Count,
            };
            items[next].Focus();
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
            bool back = Keyboard.Modifiers == ModifierKeys.Shift;
            if (back)
            {
                if (index > 0) items[index - 1].Focus();
                else MoreShelfSearch.Focus();
            }
            else
            {
                if (index < items.Count - 1) items[index + 1].Focus();
                else if (Vm.IsMoreShelvesBatchMode) MoreShelvesBatchCancel.Focus();
                else MoreShelfSearch.Focus();
            }
        }
    }

    /// <summary>批量模式下底部「取消 / 删除所选」按钮的 Tab 循环。</summary>
    private void OnMoreShelvesPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (!Vm.IsMoreShelvesBatchMode || e.Key != Key.Tab) return;
        bool inCancel = Equals(e.OriginalSource, MoreShelvesBatchCancel);
        bool inDelete = Equals(e.OriginalSource, MoreShelvesBatchDelete);
        if (!inCancel && !inDelete) return;

        e.Handled = true;
        bool back = Keyboard.Modifiers == ModifierKeys.Shift;
        if (inCancel)
        {
            if (back) GetMoreShelfButtons().LastOrDefault()?.Focus();
            else MoreShelvesBatchDelete.Focus();
        }
        else
        {
            if (back) MoreShelvesBatchCancel.Focus();
            else MoreShelfSearch.Focus();
        }
    }

    private void OnMoreShelfItemRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { DataContext: ShelfTabVm tab } button)
        {
            e.Handled = true;
            OpenShelfMenuFromTab(button, tab, e.GetPosition(button));
        }
    }

    /// <summary>走查探针：按标签右键的同一路径打开管理菜单；clickInAnchor 为标签坐标系的点击位置。</summary>
    internal void OpenShelfMenuForProbe(FrameworkElement anchor, ShelfTabVm tab, Point? clickInAnchor = null)
        => OpenShelfMenuFromTab(anchor, tab, clickInAnchor);

    /// <param name="clickInAnchor">右键点击位置（锚点坐标系，DIP）；左键 / 键盘打开传 null。</param>
    private void OpenShelfMenuFromTab(FrameworkElement? anchor, ShelfTabVm? tab, Point? clickInAnchor = null)
    {
        if (tab is null || tab.IsAllBooks) return;
        _shelfMenuAnchor = anchor;
        // PlacementTarget 必须在 IsShelfMenuOpen 变为 true 之前设好：
        // XAML 的 IsOpen 绑定会比 PropertyChanged 订阅先收到通知，晚设会导致弹出位置滞后一次。
        ShelfMenuPopup.PlacementTarget = anchor ?? ShelfMoreButton;
        _shelfMenuPlacement = clickInAnchor is { } click
            ? CaptureRightClickPlacement(ShelfMenuPopup.PlacementTarget as FrameworkElement ?? anchor ?? ShelfMoreButton, click)
            : null;
        Vm.OpenShelfMenuCommand.Execute(tab);
    }

    /// <summary>「⋯」左键 / 键盘打开不是右键，清除可能残留的右键坐标，让管理菜单回到按钮下方。</summary>
    private void OnShelfMoreButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _shelfMenuAnchor = ShelfMoreButton;
        ShelfMenuPopup.PlacementTarget = ShelfMoreButton;
        _shelfMenuPlacement = null;
        Vm.OpenShelfMenuCommand.Execute(null);
    }

    // ---- 浮层状态联动 ----

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ShelfViewModel.IsBookBatchMode):
                SyncBookBatchLayout();
                break;

            case nameof(ShelfViewModel.IsCopyTargetOpen):
                SyncCopyTargetPopup();
                break;

            case nameof(ShelfViewModel.IsSortPopupOpen):
                if (Vm.IsSortPopupOpen)
                {
                    SortPopup.PlacementTarget = SortButton;
                    RunWhenLoaded(() => GetSortFieldButtons().FirstOrDefault(b => Equals(b.Tag, true))?.Focus());
                }
                else
                {
                    SortButton.Focus();
                }
                break;

            case nameof(ShelfViewModel.IsShelfMenuOpen):
                if (Vm.IsShelfMenuOpen)
                {
                    RunWhenLoaded(() => RenameShelfMenuItem.Focus());
                }
                else
                {
                    // 关闭时复位为 ⋯ 按钮，保证下次从 ⋯ 打开时目标正确；
                    // 来源标签若随「更多」弹层一起消失，则回「更多」按钮
                    ShelfMenuPopup.PlacementTarget = ShelfMoreButton;
                    if (_shelfMenuAnchor is { IsLoaded: true })
                        _shelfMenuAnchor.Focus();
                    else
                        _moreShelvesButton?.Focus();
                }
                break;

            case nameof(ShelfViewModel.CurrentShelfName):
                RenderShelfTabs();
                break;

            case nameof(ShelfViewModel.IsMoreShelvesOpen):
                if (Vm.IsMoreShelvesOpen)
                {
                    RunWhenLoaded(() =>
                    {
                        if (_moreShelvesFocusShelfId is { } shelfId
                            && MoreShelfList.ItemsSource is IEnumerable<ShelfTabVm> items
                            && items.FirstOrDefault(t => t.Id == shelfId) is { } target
                            && MoreShelfList.ItemContainerGenerator.ContainerFromItem(target) is FrameworkElement container
                            && FindVisualChild<Button>(container) is { } itemButton)
                        {
                            itemButton.Focus();
                            return;
                        }
                        MoreShelfSearch.Focus();
                    });
                }
                else
                {
                    _moreShelvesFocusShelfId = null;
                    if (!Vm.IsAnyPopupOpen)
                    {
                        if (_moreShelvesReturnToCurrent)
                            RunWhenLoaded(() => FindTabButton(Vm.CurrentShelfId)?.Focus());
                        else
                            _moreShelvesButton?.Focus();
                    }
                    _moreShelvesReturnToCurrent = false;
                }
                break;

            case nameof(ShelfViewModel.IsBookMenuOpen):
                if (Vm.IsBookMenuOpen)
                    RunWhenLoaded(() => BookOwnershipButton.Focus());
                else if (!Vm.IsBookSubmenuOpen && !Vm.IsShelfNameDialogOpen)
                    _menuAnchor?.Focus();
                break;

            case nameof(ShelfViewModel.IsBookSubmenuOpen):
                if (Vm.IsBookSubmenuOpen)
                {
                    BookShelfScroll.MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height - 140);
                    BookSubmenuPopup.PlacementTarget = BookOwnershipButton;
                    RunWhenLoaded(() => GetSubmenuButtons().FirstOrDefault()?.Focus());
                }
                else if (Vm.IsBookMenuOpen)
                {
                    BookOwnershipButton.Focus();
                }
                break;

            case nameof(ShelfViewModel.IsShelfNameDialogOpen):
                if (Vm.IsShelfNameDialogOpen)
                    RunWhenLoaded(() => { ShelfNameInput.Focus(); ShelfNameInput.SelectAll(); });
                break;
        }
    }

    private void OnFocusRequested(object? sender, ShelfFocusRequest request)
    {
        RunWhenLoaded(() =>
        {
            switch (request.Target)
            {
                case ShelfFocusTarget.CurrentTab:
                    long? shelfId = request.Argument as long? ?? Vm.CurrentShelfId;
                    if (FindTabButton(shelfId) is { } tabButton)
                        tabButton.Focus();
                    else
                        _moreShelvesButton?.Focus();
                    break;
                case ShelfFocusTarget.NewShelfButton:
                    NewShelfButton.Focus();
                    break;
                case ShelfFocusTarget.SortButton:
                    SortButton.Focus();
                    break;
                case ShelfFocusTarget.MoreButton:
                    ShelfMoreButton.Focus();
                    break;
                case ShelfFocusTarget.MoreShelvesButton:
                    if (_moreShelvesButton is { IsLoaded: true, IsVisible: true })
                        _moreShelvesButton.Focus();
                    else
                        FindTabButton(Vm.CurrentShelfId)?.Focus();
                    break;
                case ShelfFocusTarget.ShelfNameInput:
                    ShelfNameInput.Focus();
                    ShelfNameInput.SelectAll();
                    break;
                case ShelfFocusTarget.SearchBox:
                    ShelfSearch.Focus();
                    break;
                case ShelfFocusTarget.ImportEmptyButton:
                    ImportEmptyButton.Focus();
                    break;
                case ShelfFocusTarget.BookBatchCopyButton:
                    if (Vm.IsBookBatchMode) BookBatchCopy.Focus();
                    else FindTabButton(Vm.CurrentShelfId)?.Focus();
                    break;
                case ShelfFocusTarget.BookBatchDeleteButton:
                    if (Vm.IsBookBatchMode) BookBatchDelete.Focus();
                    else FindTabButton(Vm.CurrentShelfId)?.Focus();
                    break;
                case ShelfFocusTarget.BookCardOrNeighbor:
                    FocusBookOrNeighbor(request.Argument as ShelfBookFocusHint);
                    break;
            }
        });
    }

    private void RunWhenLoaded(Action action)
        => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, action);

    private void FocusBookOrNeighbor(ShelfBookFocusHint? hint)
    {
        if (hint is not null)
        {
            var card = Containers(BookGrid.ItemContainerGenerator)
                .Select(c => FindVisualChild<Button>(c))
                .FirstOrDefault(b => b is not null && Equals(b.Tag, hint.BookId));
            if (card is not null) { card.Focus(); return; }
        }

        if (Vm.Books.Count > 0)
        {
            int index = hint is null ? 0 : Math.Clamp(hint.Index, 0, Vm.Books.Count - 1);
            var container = BookGrid.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            if (container is not null && FindVisualChild<Button>(container) is { } neighbor)
            {
                neighbor.Focus();
                return;
            }
        }

        if (Vm.IsNoMatch) ShelfSearch.Focus();
        else ImportEmptyButton.Focus();
    }

    private static IEnumerable<DependencyObject> Containers(ItemContainerGenerator generator)
    {
        for (int i = 0; i < generator.Items.Count; i++)
            if (generator.ContainerFromIndex(i) is { } container)
                yield return container;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T hit) return hit;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            if (FindVisualChild<T>(VisualTreeHelper.GetChild(parent, i)) is { } found)
                return found;
        }
        return null;
    }

    // ---- 轻遮罩：外部第一次点击只关闭浮层 ----

    private void OnCaptureClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm.ClosePopupsCommand.Execute(null);
    }

    /// <summary>
    /// 轻遮罩会截获浮层打开期间的全部鼠标事件；右键另一张书卡 / 书架标签时穿透命中下层目标，
    /// 直接切换菜单，否则右键空白处仍只关闭浮层。
    /// </summary>
    private void OnCaptureRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HandleCaptureRightClick(e.GetPosition(ShelfPanel));
    }

    private void HandleCaptureRightClick(Point point)
    {
        Vm.ClosePopupsCommand.Execute(null);

        var hit = ShelfPanel.InputHitTest(point) as DependencyObject;
        Point screenPoint = ShelfPanel.PointToScreen(point);
        if (FindVisualAncestor<Button>(hit) is { } button)
        {
            // 把面板坐标系的点击位置换算到命中目标坐标系，供菜单左上角对齐鼠标
            Point clickInTarget = button.PointFromScreen(screenPoint);
            if (button.DataContext is ShelfItemVm vm)
            {
                OpenBookMenu(button, vm, clickInTarget);
                return;
            }
            if (button.DataContext is ShelfTabVm tab)
            {
                OpenShelfMenuFromTab(button, tab, clickInTarget);
                return;
            }
            if (ReferenceEquals(button, ShelfMoreButton))
            {
                _shelfMenuAnchor = ShelfMoreButton;
                ShelfMenuPopup.PlacementTarget = ShelfMoreButton;
                _shelfMenuPlacement = CaptureRightClickPlacement(ShelfMoreButton, clickInTarget);
                Vm.OpenShelfMenuCommand.Execute(null);
            }
        }
    }

    // ---- 排序弹层键盘 ----

    private void OnSortTriggerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down || e.Key == Key.Enter || e.Key == Key.Space)
        {
            if (!Vm.IsSortPopupOpen)
            {
                e.Handled = true;
                Vm.ToggleSortPopupCommand.Execute(null);
            }
        }
    }

    private List<Button> GetSortFieldButtons()
        => Containers(SortOptionList.ItemContainerGenerator)
            .Select(c => FindVisualChild<Button>(c))
            .Where(b => b is not null).Cast<Button>().ToList();

    private List<Button> GetSubmenuButtons()
        => Containers(BookShelfList.ItemContainerGenerator)
            .Select(c => FindVisualChild<Button>(c))
            .Where(b => b is not null).Cast<Button>().ToList();

    private void OnSortPopupKeyDown(object sender, KeyEventArgs e)
    {
        var fields = GetSortFieldButtons();
        if (fields.Count == 0) return;
        int fieldIndex = fields.FindIndex(b => b.IsKeyboardFocused);

        if (e.Key == Key.Up || e.Key == Key.Down)
        {
            if (fieldIndex < 0) return;
            e.Handled = true;
            int delta = e.Key == Key.Down ? 1 : -1;
            fields[(fieldIndex + delta + fields.Count) % fields.Count].Focus();
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
            bool inFields = fieldIndex >= 0;
            if (inFields)
            {
                var target = Vm.IsSortAscending ? SortAscButton : SortDescButton;
                target.Focus();
            }
            else
            {
                var selected = fields.FirstOrDefault(b => Equals(b.Tag, true)) ?? fields[0];
                selected.Focus();
            }
        }
        else if (fieldIndex < 0 && (e.Key == Key.Left || e.Key == Key.Right))
        {
            e.Handled = true;
            var direction = (e.Key == Key.Left) == Vm.IsSortAscending
                ? ShelfSortDirection.Ascending
                : ShelfSortDirection.Descending;
            Vm.SelectSortDirectionCommand.Execute(direction);
        }
    }

    // ---- 书籍卡片与菜单键盘 ----

    private void OnBookCardRightClick(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is { } card
            && card.DataContext is ShelfItemVm vm)
        {
            e.Handled = true;
            // 多选态禁用单本右键菜单，避免与批量勾选的作用范围混淆
            if (Vm.IsBookBatchMode) return;
            // 点击位置取卡片坐标系，菜单左上角将直接对齐该位置
            OpenBookMenu(card, vm, e.GetPosition(card));
        }
    }

    private void OnBookCardKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm.IsBookBatchMode && (e.Key == Key.Apps
                                   || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)))
        {
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Apps && !(e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) return;
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is { } card
            && card.DataContext is ShelfItemVm vm)
        {
            e.Handled = true;
            OpenBookMenu(card, vm);
        }
    }

    /// <param name="clickPointInAnchor">右键点击位置（锚点坐标系，DIP）；键盘打开传 null。</param>
    private void OpenBookMenu(FrameworkElement anchor, ShelfItemVm vm, Point? clickPointInAnchor = null)
    {
        _menuAnchor = anchor;
        // 同 ShelfMenuPopup：先设 PlacementTarget，再让 IsBookMenuOpen 触发 IsOpen 绑定打开弹层
        BookMenuPopup.PlacementTarget = anchor;
        _bookMenuPlacement = clickPointInAnchor is { } click
            ? CaptureRightClickPlacement(anchor, click)
            : null;
        Vm.OpenBookMenuCommand.Execute(vm);
    }

    private void OnBookOwnershipClick(object sender, RoutedEventArgs e)
    {
        Vm.IsBookSubmenuOpen = !Vm.IsBookSubmenuOpen;
    }

    private void OnBookOwnershipKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Right || e.Key == Key.Enter || e.Key == Key.Space)
        {
            e.Handled = true;
            Vm.IsBookSubmenuOpen = true;
        }
    }

    private void OnBookMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Right)
        {
            e.Handled = true;
            Vm.IsBookSubmenuOpen = true;
        }
        else if (e.Key == Key.Up || e.Key == Key.Down)
        {
            var items = new[] { BookOwnershipButton, RemoveFromCurrentShelfMenuItem, DeleteBookMenuItem }
                .Where(b => b.IsVisible).ToList();
            int index = items.FindIndex(b => b.IsKeyboardFocused);
            if (index < 0) return;
            e.Handled = true;
            int delta = e.Key == Key.Down ? 1 : -1;
            items[(index + delta + items.Count) % items.Count].Focus();
        }
    }

    private void OnBookSubmenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left)
        {
            e.Handled = true;
            Vm.IsBookSubmenuOpen = false;
        }
        else if (e.Key == Key.Up || e.Key == Key.Down)
        {
            var items = GetSubmenuButtons().Concat([NewShelfFromBookMenuItem]).ToList();
            int index = items.FindIndex(b => b.IsKeyboardFocused);
            if (index < 0) return;
            e.Handled = true;
            int delta = e.Key == Key.Down ? 1 : -1;
            items[(index + delta + items.Count) % items.Count].Focus();
        }
    }

    // ---- 命名对话框与 Esc 分级关闭 ----

    private void OnShelfNameInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Vm.SubmitShelfNameCommand.Execute(null);
        }
    }

    private void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab) return;
        e.Handled = true;
        var order = new Control[] { ShelfNameInput, ShelfNameCancel, ShelfNameConfirm };
        int index = Array.FindIndex(order, c => c.IsKeyboardFocused);
        int next = (index + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1) + order.Length) % order.Length;
        order[next].Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleBookBatchPreviewKeyDown(e)) return;
        if (e.Key != Key.Escape) return;
        if (Vm.IsShelfNameDialogOpen)
        {
            e.Handled = true;
            Vm.CancelShelfNameDialogCommand.Execute(null);
        }
        else if (Vm.IsBookSubmenuOpen)
        {
            e.Handled = true;
            Vm.IsBookSubmenuOpen = false;
        }
        else if (Vm.IsAnyPopupOpen)
        {
            e.Handled = true;
            Vm.ClosePopupsCommand.Execute(null);
        }
    }

    // ---- 弹出位置：优先展开方向 + 贴边翻转 + 夹在窗口内 ----

    private static double Clamp(double value, double min, double max)
        => max < min ? min : Math.Clamp(value, min, max);

    private CustomPopupPlacement[] SortPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var work = SystemParameters.WorkArea;
        double x = Clamp(targetPoint.X + targetSize.Width - popupSize.Width,
            12, work.Right - popupSize.Width - 12);
        double y = targetPoint.Y + targetSize.Height + 6;
        if (y + popupSize.Height > work.Bottom - 12)
            y = targetPoint.Y - popupSize.Height - 6;
        y = Clamp(y, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    /// <summary>
    /// 在打开菜单前（目标已加载）记录鼠标屏幕坐标与目标原点；
    /// CustomPopupPlacement 使用设备像素，与 PointToScreen 同一坐标空间，
    /// 因此回调触发时即使目标随浮层互斥而卸载，定位依然准确。
    /// </summary>
    private static RightClickPlacement CaptureRightClickPlacement(FrameworkElement target, Point clickInTarget)
    {
        var dpi = VisualTreeHelper.GetDpi(target);
        return new RightClickPlacement(
            target.PointToScreen(clickInTarget),
            target.PointToScreen(new Point(0, 0)),
            dpi.DpiScaleX, dpi.DpiScaleY);
    }

    /// <summary>
    /// 右键菜单左上角对齐鼠标点击位置；仅当贴近工作区右 / 下边缘时向左 / 向上翻转，避免菜单被裁切。
    /// 返回相对 PlacementTarget 左上角的设备像素偏移；非右键打开返回 null，由调用方回退到锚点逻辑。
    /// </summary>
    private static CustomPopupPlacement[]? PlaceMenuAtClick(
        Size popupSize, RightClickPlacement? placement, PopupPrimaryAxis axis)
    {
        if (placement is not { } p) return null;
        var work = SystemParameters.WorkArea;
        double right = work.Right * p.DpiScaleX;
        double bottom = work.Bottom * p.DpiScaleY;
        double marginX = 12 * p.DpiScaleX;
        double marginY = 12 * p.DpiScaleY;
        double x = p.MouseScreen.X;
        double y = p.MouseScreen.Y;
        if (x + popupSize.Width > right - marginX)
            x = p.MouseScreen.X - popupSize.Width;
        if (y + popupSize.Height > bottom - marginY)
            y = p.MouseScreen.Y - popupSize.Height;
        x = Clamp(x, marginX, right - popupSize.Width - marginX);
        y = Clamp(y, marginY, bottom - popupSize.Height - marginY);
        return [new CustomPopupPlacement(
            new Point(x - p.TargetScreen.X, y - p.TargetScreen.Y), axis)];
    }

    private CustomPopupPlacement[] ShelfMenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        if (PlaceMenuAtClick(popupSize, _shelfMenuPlacement, PopupPrimaryAxis.Vertical) is { } atClick)
            return atClick;

        var work = SystemParameters.WorkArea;
        double x = Clamp(targetPoint.X, 12, work.Right - popupSize.Width - 12);
        double y = targetPoint.Y + targetSize.Height + 6;
        if (y + popupSize.Height > work.Bottom - 12)
            y = targetPoint.Y - popupSize.Height - 6;
        y = Clamp(y, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Vertical)];
    }

    private CustomPopupPlacement[] BookMenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        if (PlaceMenuAtClick(popupSize, _bookMenuPlacement, PopupPrimaryAxis.Horizontal) is { } atClick)
            return atClick;

        // 键盘打开：没有点击位置，回退到锚定卡片旁的原逻辑
        var work = SystemParameters.WorkArea;
        double x = targetPoint.X + 8;
        if (x + popupSize.Width > work.Right - 12)
            x = targetPoint.X + targetSize.Width - popupSize.Width - 8;
        x = Clamp(x, 12, work.Right - popupSize.Width - 12);
        double y = Clamp(targetPoint.Y + 8, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private CustomPopupPlacement[] MoreShelvesPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        // 直接以 PlacementTarget（「更多」按钮）左上角为原点做相对定位：
        // 右边缘对齐按钮、下方 6px 展开，不掺入 DIP 工作区坐标，避免不同窗口位置 / DPI 下大幅偏移。
        // 弹层固定 320 高，列表区内部滚动，无需向上翻转。
        var target = MoreShelvesPopup.PlacementTarget as FrameworkElement
                     ?? (FrameworkElement?)_moreShelvesButton ?? this;
        var dpi = VisualTreeHelper.GetDpi(target);
        double gap = 6 * dpi.DpiScaleY;
        double x = targetPoint.X + targetSize.Width - popupSize.Width;
        double y = targetPoint.Y + targetSize.Height + gap;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    /// <summary>
    /// 「复制到书架」弹层：右边缘对齐按钮、下方 6px 展开；底部空间不足时翻到按钮上方。
    /// 只使用回调给出的 targetPoint / targetSize 相对偏移，不借用其它弹层的 PlacementTarget。
    /// </summary>
    private CustomPopupPlacement[] CopyTargetPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var target = CopyTargetPopup.PlacementTarget as FrameworkElement ?? BookBatchCopy;
        var dpi = VisualTreeHelper.GetDpi(target);
        double gap = 6 * dpi.DpiScaleY;
        // PlacePoint 是相对 PlacementTarget 左上角的设备像素偏移，targetPoint 为 (0,0)；
        // 右边缘对齐按钮、下方 6px，底部空间不足时向上翻转到按钮上方。
        var screenTopLeft = target.PointToScreen(new Point(0, 0));
        double x = targetSize.Width - popupSize.Width;
        double minX = 12 * dpi.DpiScaleX - screenTopLeft.X;
        if (x < minX) x = minX;
        double y = targetSize.Height + gap;
        double workBottom = SystemParameters.WorkArea.Bottom * dpi.DpiScaleY - 12 * dpi.DpiScaleY;
        if (screenTopLeft.Y + y + popupSize.Height > workBottom)
            y = -popupSize.Height - gap;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Vertical)];
    }

    private CustomPopupPlacement[] BookSubmenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var work = SystemParameters.WorkArea;
        double x = targetPoint.X + targetSize.Width + 2;
        if (x + popupSize.Width > work.Right - 12)
            x = targetPoint.X - popupSize.Width - 2;
        x = Clamp(x, 12, work.Right - popupSize.Width - 12);
        double y = Clamp(targetPoint.Y - 4, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private static T? FindVisualAncestor<T>(DependencyObject? node) where T : FrameworkElement
    {
        while (node is not null)
        {
            if (node is T hit) return hit;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }
}

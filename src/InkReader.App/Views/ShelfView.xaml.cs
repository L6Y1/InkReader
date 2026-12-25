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
    private bool _hooked;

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
        ShelfNameDialogCard.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnDialogKeyDown));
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
    }

    /// <summary>走查探针：用固定的一组书替换书架网格的内容，并写入分区头的数量。</summary>
    internal void ShowProbeBooks(System.Collections.IEnumerable items, string countText)
    {
        BookGrid.ItemsSource = items;
        ShelfCount.Text = countText;
    }

    /// <summary>走查探针：按右键书卡的同一路径打开书籍菜单，用于核对弹出位置。</summary>
    internal void OpenBookMenuForProbe(Button card, ShelfItemVm vm) => OpenBookMenu(card, vm);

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
    /// 单行定高切换条：按可用宽度装前缀标签，超出折叠进「更多 (N)」；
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
        ShelfTabStrip.MaxWidth = Math.Max(0, barWidth - reserved);
        var widths = tabs.Select(MeasureTabWidth).ToList();
        double total = widths.Sum() + gap * Math.Max(0, tabs.Count - 1);
        const double moreReserve = 96 + gap;

        List<ShelfTabVm> shown;
        List<ShelfTabVm> hidden;
        if (barWidth > 0 && total + reserved > barWidth)
        {
            double budget = barWidth - reserved - moreReserve;
            double used = 0;
            int k = 0;
            for (int i = 0; i < tabs.Count; i++)
            {
                double add = widths[i] + (k > 0 ? gap : 0);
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

        if (hidden.Count > 0)
        {
            _moreShelvesButton = CreateMoreShelvesButton(hidden.Count);
            ShelfTabStrip.Children.Add(_moreShelvesButton);
        }
        else if (Vm.IsMoreShelvesOpen)
        {
            Vm.ClosePopupsCommand.Execute(null);
        }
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
            OpenShelfMenuFromTab(button, tab);
        };
        button.PreviewKeyDown += (_, e) => OnTabKeyDown(e, tab);
        return button;
    }

    private Button CreateMoreShelvesButton(int count)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ShelfMoreButton"),
            Margin = new Thickness(0, 0, 6, 0),
            Command = Vm.ToggleMoreShelvesCommand,
            ToolTip = $"更多书架（{count}）",
        };
        AutomationProperties.SetName(button, $"更多书架，还有 {count} 个");
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Path
        {
            Style = (Style)FindResource("IconPath"),
            Width = 14,
            Height = 14,
            Data = (Geometry)FindResource("Ico.More"),
            Stroke = (Brush)FindResource("Ink.Text2"),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Margin = new Thickness(0, 0, 5, 0),
        });
        content.Children.Add(new TextBlock { Text = "更多", VerticalAlignment = VerticalAlignment.Center });
        var badge = new Border
        {
            Style = (Style)FindResource("ShelfMoreCountBorder"),
            Margin = new Thickness(5, 0, 0, 0),
            Child = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("Ink.Text2"),
            },
        };
        content.Children.Add(badge);
        button.Content = content;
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

    private void OpenMoreShelves(long? focusShelfId = null, bool returnFocusToCurrent = false)
    {
        if (_moreShelvesButton is null || !_moreShelvesButton.IsVisible) return;
        _moreShelvesFocusShelfId = focusShelfId;
        _moreShelvesReturnToCurrent = returnFocusToCurrent;
        double windowHeight = Window.GetWindow(this)?.ActualHeight ?? SystemParameters.WorkArea.Height;
        MoreShelfScroll.MaxHeight = Math.Max(120, Math.Min(windowHeight, SystemParameters.WorkArea.Height) - 180);
        // 与所有浮层一致：先设 PlacementTarget，再让 IsMoreShelvesOpen 触发 IsOpen 绑定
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

    private void OnMoreShelfItemKeyDown(object sender, KeyEventArgs e)
    {
        var items = GetMoreShelfButtons();
        int index = items.FindIndex(b => b.IsKeyboardFocused);
        if (index < 0) return;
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
                else MoreShelfSearch.Focus();
            }
        }
    }

    private void OnMoreShelfItemRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { DataContext: ShelfTabVm tab })
        {
            e.Handled = true;
            OpenShelfMenuFromTab(sender as FrameworkElement, tab);
        }
    }

    private void OpenShelfMenuFromTab(FrameworkElement? anchor, ShelfTabVm? tab)
    {
        if (tab is null || tab.IsAllBooks) return;
        _shelfMenuAnchor = anchor;
        // PlacementTarget 必须在 IsShelfMenuOpen 变为 true 之前设好：
        // XAML 的 IsOpen 绑定会比 PropertyChanged 订阅先收到通知，晚设会导致弹出位置滞后一次。
        ShelfMenuPopup.PlacementTarget = anchor ?? ShelfMoreButton;
        Vm.OpenShelfMenuCommand.Execute(tab);
    }

    // ---- 浮层状态联动 ----

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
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
        if (FindVisualAncestor<Button>(hit) is { } button)
        {
            if (button.DataContext is ShelfItemVm vm)
            {
                OpenBookMenu(button, vm);
                return;
            }
            if (button.DataContext is ShelfTabVm tab)
            {
                OpenShelfMenuFromTab(button, tab);
                return;
            }
            if (ReferenceEquals(button, ShelfMoreButton))
            {
                _shelfMenuAnchor = ShelfMoreButton;
                ShelfMenuPopup.PlacementTarget = ShelfMoreButton;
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
            OpenBookMenu(card, vm);
        }
    }

    private void OnBookCardKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Apps && !(e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) return;
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is { } card
            && card.DataContext is ShelfItemVm vm)
        {
            e.Handled = true;
            OpenBookMenu(card, vm);
        }
    }

    private void OpenBookMenu(FrameworkElement anchor, ShelfItemVm vm)
    {
        _menuAnchor = anchor;
        // 同 ShelfMenuPopup：先设 PlacementTarget，再让 IsBookMenuOpen 触发 IsOpen 绑定打开弹层
        BookMenuPopup.PlacementTarget = anchor;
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

    private CustomPopupPlacement[] ShelfMenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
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
        var work = SystemParameters.WorkArea;
        double x = Clamp(targetPoint.X + targetSize.Width - popupSize.Width,
            12, work.Right - popupSize.Width - 12);
        double y = targetPoint.Y + targetSize.Height + 6;
        if (y + popupSize.Height > work.Bottom - 12)
            y = targetPoint.Y - popupSize.Height - 6;
        y = Clamp(y, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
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

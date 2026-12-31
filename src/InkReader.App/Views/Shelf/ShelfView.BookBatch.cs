using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 长按书卡启动的书籍多选交互：长按手势、点击分派、底部操作栏与目标弹层的键盘和焦点。
/// 纯视觉与输入处理，业务状态由 <see cref="ShelfViewModel"/> 的 ShelfBookBatch.cs 驱动。
/// </summary>
public partial class ShelfView
{
    private const double LongPressMs = 350;
    private const double LongPressMoveTolerance = 8;
    private const double SuppressClickMs = 220;

    private readonly DispatcherTimer _longPressTimer =
        new() { Interval = TimeSpan.FromMilliseconds(LongPressMs) };
    private Point _longPressOrigin;
    private ShelfItemVm? _longPressVm;
    private Button? _pressCard;
    private DateTime _suppressBookClickUntil = DateTime.MinValue;
    private bool _suppressNextBookClick;

    private void InitBookBatch()
    {
        _longPressTimer.Tick += OnLongPressTick;
        BookGrid.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnBookCardPressDown));
        BookGrid.AddHandler(UIElement.PreviewMouseMoveEvent,
            new MouseEventHandler(OnBookCardPressMove));
        BookGrid.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(OnBookCardPressUp));
        BookGrid.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnBookCardClick),
            handledEventsToo: true);
        BookGrid.AddHandler(UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnBookCardBatchKeyDown));
        CopyTargetPopup.AddHandler(UIElement.PreviewKeyDownEvent,
            new KeyEventHandler(OnCopyTargetKeyDown));
    }

    // ---- 长按手势 ----

    private void OnBookCardPressDown(object sender, MouseButtonEventArgs e)
    {
        _suppressNextBookClick = false;
        if (e.ChangedButton != MouseButton.Left || Vm.IsAnyPopupOpen) return;
        var origin = e.OriginalSource as DependencyObject ?? e.Source as DependencyObject;
        if (origin is not null && FindVisualAncestor<Button>(origin) is { Name: "HoverSelectButton" })
            return;
        if (FindVisualAncestor<Button>(origin) is not { } card
            || card.DataContext is not ShelfItemVm vm) return;
        _longPressOrigin = e.GetPosition(card);
        _longPressVm = vm;
        _pressCard = card;
        _longPressTimer.Stop();
        // 多选态内按住并移动同样拖单本，但不再启动长按计时
        if (!Vm.IsBookBatchMode) _longPressTimer.Start();
    }

    private void OnBookCardPressMove(object sender, MouseEventArgs e)
    {
        if (_longPressVm is null || _pressCard is null) return;
        Point now = e.GetPosition(_pressCard);
        double dx = now.X - _longPressOrigin.X, dy = now.Y - _longPressOrigin.Y;
        if (Math.Sqrt(dx * dx + dy * dy) <= LongPressMoveTolerance) return;
        var vm = _longPressVm;
        var card = _pressCard;
        bool includeBatchSelection = Vm.IsBookBatchMode;
        // 移动超容差与长按互斥：取消长按并启动拖放；多选态下拖全部已勾选书籍
        CancelLongPress();
        StartBookDrag(card, vm, includeBatchSelection);
    }

    private void OnBookCardPressUp(object sender, MouseButtonEventArgs e) => CancelLongPress();

    private void CancelLongPress()
    {
        _longPressTimer.Stop();
        _longPressVm = null;
        _pressCard = null;
    }

    private void OnLongPressTick(object? sender, EventArgs e)
    {
        var vm = _longPressVm;
        CancelLongPress();
        if (vm is null) return;
        // 长按打开详情页（方案 A）；吞掉松手 Click，避免同时进入阅读页。
        _suppressNextBookClick = true;
        _suppressBookClickUntil = DateTime.UtcNow.AddMilliseconds(SuppressClickMs);
        Vm.OpenBookDetailCommand.Execute(vm);
    }

    // ---- 书卡点击分派与键盘 ----

    private void OnBookCardClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src
            && FindVisualAncestor<Button>(src) is { Name: "HoverSelectButton" } hoverBtn
            && hoverBtn.DataContext is ShelfItemVm hoverVm)
        {
            e.Handled = true;
            _suppressNextBookClick = false;
            Vm.EnterBookBatchModeCommand.Execute(hoverVm);
            return;
        }
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is not { } card
            || card.DataContext is not ShelfItemVm vm) return;
        e.Handled = true;
        // 长按 / Ctrl+M 进入多选时松手必然产生一次 Click，必须先吞掉，
        // 否则会把刚默认选中的那本书立刻反选取消（与原型口径一致）。
        if (_suppressNextBookClick)
        {
            _suppressNextBookClick = false;
            return;
        }
        if (DateTime.UtcNow < _suppressBookClickUntil) return;
        if (Vm.IsBookBatchMode)
        {
            Vm.ToggleBookBatchSelectionCommand.Execute(vm);
            return;
        }
        Vm.OpenBookCommand.Execute(vm);
    }

    private void OnBookCardBatchKeyDown(object sender, KeyEventArgs e)
    {
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is not { } card
            || card.DataContext is not ShelfItemVm vm) return;

        if (e.Key == Key.M && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            // 键盘与读屏兜底入口：与长按等价
            e.Handled = true;
            _suppressBookClickUntil = DateTime.UtcNow.AddMilliseconds(SuppressClickMs);
            Vm.EnterBookBatchModeCommand.Execute(vm);
        }
        else if (Vm.IsBookBatchMode && (e.Key == Key.Enter || e.Key == Key.Space))
        {
            e.Handled = true;
            Vm.ToggleBookBatchSelectionCommand.Execute(vm);
        }
    }

    /// <summary>由主 OnPreviewKeyDown 调用，处理多选态与复制目标弹层的 Esc / Tab。</summary>
    private bool HandleBookBatchPreviewKeyDown(KeyEventArgs e)
    {
        if (Vm.IsCopyTargetOpen)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Vm.CloseCopyTargetsCommand.Execute(null);
                BookBatchCopy.Focus();
                return true;
            }
            return false;
        }
        if (!Vm.IsBookBatchMode) return false;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Vm.ExitBookBatchModeCommand.Execute(null);
            return true;
        }
        if (e.Key == Key.Tab)
        {
            var stops = new FrameworkElement[]
            {
                BookBatchSelectAll, BookBatchCopy, BookBatchRemove, BookBatchDelete, BookBatchCancel,
            }.Where(b => b.IsEnabled).ToArray();
            if (stops.Length == 0) return false;
            e.Handled = true;
            int index = Array.FindIndex(stops, b => b.IsKeyboardFocused);
            if (index < 0)
                stops[Keyboard.Modifiers == ModifierKeys.Shift ? ^1 : 0].Focus();
            else
                stops[(index + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1) + stops.Length) % stops.Length].Focus();
            return true;
        }
        return false;
    }

    private void OnCopyTargetKeyDown(object sender, KeyEventArgs e)
    {
        if (!Vm.IsCopyTargetOpen) return;
        if (e.Key == Key.Up || e.Key == Key.Down)
        {
            var items = Containers(CopyTargetList.ItemContainerGenerator)
                .Select(c => FindVisualChild<Button>(c))
                .Where(b => b is not null).Cast<Button>().ToList();
            if (items.Count == 0) return;
            e.Handled = true;
            int index = items.FindIndex(b => b.IsKeyboardFocused);
            int next = index < 0
                ? (e.Key == Key.Up ? items.Count - 1 : 0)
                : (index + (e.Key == Key.Down ? 1 : -1) + items.Count) % items.Count;
            items[next].Focus();
        }
        else if (e.Key == Key.Tab)
        {
            var items = Containers(CopyTargetList.ItemContainerGenerator)
                .Select(c => FindVisualChild<Button>(c))
                .Where(b => b is not null).Cast<Button>().ToList();
            var stops = items.Cast<FrameworkElement>()
                .Concat([CopyTargetNew, CopyTargetCancel, CopyTargetOk])
                .Where(b => b.IsEnabled).ToArray();
            if (stops.Length == 0) return;
            e.Handled = true;
            int index = Array.FindIndex(stops, b => b.IsKeyboardFocused);
            if (index < 0)
                stops[Keyboard.Modifiers == ModifierKeys.Shift ? ^1 : 0].Focus();
            else
                stops[(index + (Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1) + stops.Length) % stops.Length].Focus();
        }
    }

    /// <summary>多选模式打开时给主体留出不遮挡最后一行卡片的底部空间。</summary>
    internal void SyncBookBatchLayout()
        => ShelfBody.Margin = new Thickness(40, 24, 40, Vm.IsBookBatchMode ? 96 : 48);

    /// <summary>复制目标弹层打开前设置 PlacementTarget，并落焦到首个目标或取消按钮。</summary>
    internal void SyncCopyTargetPopup()
    {
        if (Vm.IsCopyTargetOpen)
        {
            CopyTargetPopup.PlacementTarget = BookBatchCopy;
            RunWhenLoaded(() =>
            {
                CopyTargetPopup.PlacementTarget = BookBatchCopy;
                var first = Containers(CopyTargetList.ItemContainerGenerator)
                    .Select(c => FindVisualChild<Button>(c)).FirstOrDefault();
                (first ?? (FrameworkElement)CopyTargetCancel).Focus();
            });
        }
        else if (Keyboard.FocusedElement is DependencyObject focused
                 && ReferenceEquals(FindRoot(focused), FindRoot(CopyTargetPopup.Child)))
        {
            BookBatchCopy.Focus();
        }
    }

    private static DependencyObject FindRoot(DependencyObject node)
    {
        while (VisualTreeHelper.GetParent(node) is { } parent) node = parent;
        return node;
    }
}

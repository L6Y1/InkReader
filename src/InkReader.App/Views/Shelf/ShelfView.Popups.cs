using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InkReader.App.ViewModels;

namespace InkReader.App.Views;

/// <summary>
/// 书架视图 · 浮层状态联动、聚焦回退、轻遮罩点击/右键穿透与键盘导航。
/// </summary>
public partial class ShelfView
{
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

    internal void OpenShelfMenuForProbe(FrameworkElement anchor, ShelfTabVm tab, Point? clickInAnchor = null)
        => OpenShelfMenuFromTab(anchor, tab, clickInAnchor);

    private void OpenShelfMenuFromTab(FrameworkElement? anchor, ShelfTabVm? tab, Point? clickInAnchor = null)
    {
        if (tab is null || tab.IsAllBooks) return;
        _shelfMenuAnchor = anchor;
        ShelfMenuPopup.PlacementTarget = anchor ?? ShelfMoreButton;
        _shelfMenuPlacement = clickInAnchor is { } click
            ? CaptureRightClickPlacement(ShelfMenuPopup.PlacementTarget as FrameworkElement ?? anchor ?? ShelfMoreButton, click)
            : null;
        Vm.OpenShelfMenuCommand.Execute(tab);
    }

    private void OnShelfMoreButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _shelfMenuAnchor = ShelfMoreButton;
        ShelfMenuPopup.PlacementTarget = ShelfMoreButton;
        _shelfMenuPlacement = null;
        Vm.OpenShelfMenuCommand.Execute(null);
    }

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

    private static T? FindVisualAncestor<T>(DependencyObject? node) where T : FrameworkElement
    {
        while (node is not null)
        {
            if (node is T hit) return hit;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private void OnCaptureClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm.ClosePopupsCommand.Execute(null);
    }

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

    private void OnBookCardRightClick(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualAncestor<Button>(e.OriginalSource as DependencyObject) is { } card
            && card.DataContext is ShelfItemVm vm)
        {
            e.Handled = true;
            if (Vm.IsBookBatchMode) return;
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

    private void OpenBookMenu(FrameworkElement anchor, ShelfItemVm vm, Point? clickPointInAnchor = null)
    {
        _menuAnchor = anchor;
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
}

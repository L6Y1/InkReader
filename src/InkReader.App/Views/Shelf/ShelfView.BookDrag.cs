using System.Windows;
using System.Windows.Controls;
using InkReader.App.ViewModels;
using InkReader.App.Views.Shelf;

namespace InkReader.App.Views;

/// <summary>书卡拖放负载：单本拖动仅带该书 id；多选态拖动携带全部已勾选标记。</summary>
internal readonly record struct BookDragPayload(long BookId, bool IncludeBatchSelection);

/// <summary>
/// 书卡拖放到书架标签：按住书卡移动超过容差即启动拖放，与长按互斥。
/// 非多选态只拖被按住的一本；多选态把全部已勾选书籍一起加入目标书架。
/// 纯输入与视觉处理，归属业务由 ShelfViewModel 的 ShelfBookDrag.cs 驱动。
/// </summary>
public partial class ShelfView
{
    private const string BookDragFormat = "InkReader.BookDragPayload";

    /// <summary>为可见书架标签或「管理书架 / 更多 (N)」入口注册拖放目标。</summary>
    internal void RegisterDropTarget(Button button, bool isCollapsedEntry = false)
    {
        button.AllowDrop = true;
        button.DragEnter += (_, e) => OnDragTargetEnter(button, isCollapsedEntry, e);
        button.DragOver += (_, e) => OnDragTargetEnter(button, isCollapsedEntry, e);
        button.DragLeave += (_, e) =>
        {
            if (!button.IsMouseOver) ShelfDropHighlight.SetIsActive(button, false);
        };
        button.Drop += (_, e) =>
        {
            ShelfDropHighlight.SetIsActive(button, false);
            if (!e.Data.GetDataPresent(BookDragFormat)) return;
            e.Handled = true;
            HandleDrop(button, (BookDragPayload)e.Data.GetData(BookDragFormat), isCollapsedEntry);
        };
    }

    /// <summary>由书卡的移动超容差分支调用：启动拖放并吞掉松手 Click。</summary>
    private void StartBookDrag(Button card, ShelfItemVm vm, bool includeBatchSelection)
    {
        _suppressNextBookClick = true;
        var data = new DataObject(BookDragFormat, new BookDragPayload(vm.Book.Id, includeBatchSelection));
        DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
    }

    private bool CanDropBook(Button button, bool isCollapsedEntry, DragEventArgs e)
        => e.Data.GetDataPresent(BookDragFormat)
           && (isCollapsedEntry || button.DataContext is ShelfTabVm { IsAllBooks: false });

    private void OnDragTargetEnter(Button button, bool isCollapsedEntry, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(BookDragFormat)) return;
        bool ok = CanDropBook(button, isCollapsedEntry, e);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        ShelfDropHighlight.SetIsActive(button, ok);
    }

    private void HandleDrop(Button target, BookDragPayload payload, bool isCollapsedEntry)
    {
        if (isCollapsedEntry)
        {
            Vm.HintCollapsedShelfDropCommand.Execute(null);
            return;
        }
        if (target.DataContext is ShelfTabVm { IsAllBooks: false, Id: { } shelfId })
        {
            if (payload.IncludeBatchSelection)
                Vm.DropSelectedBooksCommand.Execute(shelfId);
            else
                Vm.DropSingleBookCommand.Execute((payload.BookId, shelfId));
        }
    }

    /// <summary>走查探针：投递到与真实拖放相同的目标处理入口。</summary>
    internal void DropBookOnTabForProbe(Button target, long bookId, bool includeBatchSelection = false)
        => HandleDrop(target, new BookDragPayload(bookId, includeBatchSelection),
            ReferenceEquals(target, _moreShelvesButton));
}

using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;

namespace InkReader.App.ViewModels;

/// <summary>
/// 书卡拖放到书架标签的业务逻辑：
/// 非多选态拖动只作用于被按住的单本；多选态拖动作用于全部已勾选书籍。
/// 两者均加入目标书架并保留原归属；多选态拖放完成后自动退出多选并清空勾选。
/// </summary>
public partial class ShelfViewModel
{
    /// <summary>拖放异步写操作，供单元测试与探针等待。</summary>
    public Task? PendingSingleBookDrop { get; set; }

    [RelayCommand]
    private void DropSingleBook((long BookId, long ShelfId) payload)
        => PendingSingleBookDrop = AddBooksToShelfAsync([payload.BookId], payload.ShelfId, batch: false);

    /// <summary>多选态下拖动任一本：把全部已勾选书籍加入目标书架。</summary>
    [RelayCommand]
    private void DropSelectedBooks(long shelfId)
    {
        var ids = _selectedBookIds.ToList();
        if (!IsBookBatchMode || ids.Count == 0) return;
        PendingSingleBookDrop = AddBooksToShelfAsync(ids, shelfId, batch: true);
    }

    /// <summary>拖到折叠区入口时的明确降级提示，不静默失败。</summary>
    [RelayCommand]
    private void HintCollapsedShelfDrop()
        => _messenger.Send(new Messages.Toast("折叠的书架请在「复制到书架」中选择"));

    private async Task AddBooksToShelfAsync(IReadOnlyList<long> bookIds, long shelfId, bool batch)
    {
        try
        {
            var shelf = (await _library.ListShelvesAsync()).FirstOrDefault(s => s.Id == shelfId);
            if (shelf is null) return;

            int skipped = 0;
            foreach (long bookId in bookIds)
                if (!await _library.AddBookToShelfAsync(shelfId, bookId)) skipped++;

            if (skipped < bookIds.Count) await RefreshAsync();

            // 多选态拖放与批量复制 / 移出 / 删除一致：完成后自动退出多选并清空勾选
            if (batch) ExitBookBatchMode();

            string suffix = skipped > 0
                ? (batch ? $"（跳过 {skipped} 项已存在）" : "（已存在，跳过）")
                : string.Empty;
            string message = batch
                ? $"已将 {bookIds.Count} 本书加入「{shelf.Name}」{suffix}"
                : $"已将《{DisplayTitle((await _library.GetShelfAsync()).FirstOrDefault(b => b.Id == bookIds[0])?.Title ?? string.Empty)}》加入「{shelf.Name}」{suffix}";
            _messenger.Send(new Messages.Toast(message));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("DropBooksOnShelf", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }
}

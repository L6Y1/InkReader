using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;

namespace InkReader.App.ViewModels;

/// <summary>
/// 长按书卡启动的书籍多选管理：批量复制到多个自定义书架、移出当前书架、从书库删除。
/// 与书架批量删除共用「进入模式 → 勾选 → 二次确认 → 自动退出」骨架，全部业务状态由视图模型驱动。
/// </summary>
public partial class ShelfViewModel
{
    private readonly HashSet<long> _selectedBookIds = [];
    private readonly HashSet<long> _copyTargetIds = [];

    /// <summary>书籍多选模式（长按书卡或卡片聚焦时 Ctrl+M 启动）。</summary>
    [ObservableProperty]
    private bool _isBookBatchMode;

    /// <summary>批量复制目标书架弹层；与其他浮层互斥。</summary>
    [ObservableProperty]
    private bool _isCopyTargetOpen;

    public int BookBatchSelectedCount => _selectedBookIds.Count;
    public string BookBatchCountText => $"已选 {BookBatchSelectedCount} 本";
    public bool CanCopySelectedBooks => IsBookBatchMode && BookBatchSelectedCount > 0;
    public bool CanRemoveSelectedBooks => IsBookBatchMode && IsCustomShelfCurrent && BookBatchSelectedCount > 0;
    public bool CanDeleteSelectedBooks => CanCopySelectedBooks;
    public string BookBatchRemoveText => IsCustomShelfCurrent ? $"移出「{CurrentShelfName}」" : "移出本书架";
    public string BookBatchRemoveToolTip => IsCustomShelfCurrent
        ? $"将选中的 {BookBatchSelectedCount} 本书移出「{CurrentShelfName}」"
        : "「全部书籍」不能移出";
    public string BookBatchSelectAllText => Books.Count > 0 && Books.All(b => b.IsBatchSelected)
        ? "取消全选"
        : "全选";

    /// <summary>复制目标：全部自定义书架，排除当前书架。</summary>
    public IReadOnlyList<ShelfTabVm> CopyTargetTabs => ShelfTabs
        .Where(t => !t.IsAllBooks && t.Id != CurrentShelfId)
        .ToList();

    public int CopyTargetSelectedCount => _copyTargetIds.Count;
    public string CopyTargetTitle => $"复制 {BookBatchSelectedCount} 本书到书架";
    public string CopyTargetCountText => $"已选 {CopyTargetSelectedCount} 个书架";
    public string CopyTargetConfirmText => CopyTargetSelectedCount > 0
        ? $"复制（{BookBatchSelectedCount} 本）"
        : "复制";
    public bool CanConfirmCopy => CopyTargetSelectedCount > 0;

    /// <summary>批量书籍异步写操作，供单元测试与探针等待。</summary>
    public Task? PendingBookBatchCopy { get; set; }
    public Task? PendingBookBatchRemoval { get; set; }
    public Task? PendingBookBatchDeletion { get; set; }

    partial void OnIsBookBatchModeChanged(bool value)
    {
        if (!value)
        {
            ClearBookBatchSelection();
            IsCopyTargetOpen = false;
        }
        OnPropertyChanged(nameof(IsAnyPopupOpen));
        OnPropertyChanged(nameof(BookBatchRemoveText));
        OnPropertyChanged(nameof(CanRemoveSelectedBooks));
    }

    partial void OnIsCopyTargetOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsAnyPopupOpen));
        if (!value) ClearCopyTargetSelection();
    }

    /// <summary>列表重建（刷新 / 搜索 / 排序）后，把已勾选状态同步到新生成的卡片视图模型。</summary>
    internal void SyncBookBatchSelection()
    {
        foreach (var book in Books)
            book.IsBatchSelected = _selectedBookIds.Contains(book.Book.Id);
        NotifyBookBatchChanged();
    }

    private void NotifyBookBatchChanged()
    {
        OnPropertyChanged(nameof(BookBatchSelectedCount));
        OnPropertyChanged(nameof(BookBatchCountText));
        OnPropertyChanged(nameof(CanCopySelectedBooks));
        OnPropertyChanged(nameof(CanRemoveSelectedBooks));
        OnPropertyChanged(nameof(CanDeleteSelectedBooks));
        OnPropertyChanged(nameof(BookBatchRemoveText));
        OnPropertyChanged(nameof(BookBatchRemoveToolTip));
        OnPropertyChanged(nameof(BookBatchSelectAllText));
        OnPropertyChanged(nameof(CopyTargetTitle));
        OnPropertyChanged(nameof(CopyTargetConfirmText));
    }

    private void ClearBookBatchSelection()
    {
        _selectedBookIds.Clear();
        foreach (var book in Books)
            book.IsBatchSelected = false;
        NotifyBookBatchChanged();
    }

    [RelayCommand]
    private void EnterBookBatchMode(ShelfItemVm? vm)
    {
        ClosePopups();
        _selectedBookIds.Clear();
        IsBookBatchMode = true;
        if (vm is not null)
        {
            _selectedBookIds.Add(vm.Book.Id);
            vm.IsBatchSelected = true;
        }
        SyncBookBatchSelection();
    }

    [RelayCommand]
    private void ExitBookBatchMode() => IsBookBatchMode = false;

    [RelayCommand]
    private void ToggleBookBatchSelection(ShelfItemVm? vm)
    {
        if (!IsBookBatchMode || vm is null) return;
        long id = vm.Book.Id;
        if (_selectedBookIds.Add(id))
            vm.IsBatchSelected = true;
        else
        {
            _selectedBookIds.Remove(id);
            vm.IsBatchSelected = false;
        }
        NotifyBookBatchChanged();
    }

    [RelayCommand]
    private void ToggleSelectAllVisibleBooks()
    {
        if (!IsBookBatchMode || Books.Count == 0) return;
        bool allSelected = Books.All(b => b.IsBatchSelected);
        foreach (var book in Books)
        {
            book.IsBatchSelected = !allSelected;
            if (allSelected) _selectedBookIds.Remove(book.Book.Id);
            else _selectedBookIds.Add(book.Book.Id);
        }
        NotifyBookBatchChanged();
    }

    [RelayCommand]
    private void OpenCopyTargets()
    {
        if (!CanCopySelectedBooks) return;
        ClosePopups();
        ClearCopyTargetSelection();
        IsCopyTargetOpen = true;
        OnPropertyChanged(nameof(CopyTargetTabs));
        OnPropertyChanged(nameof(CopyTargetTitle));
        OnPropertyChanged(nameof(CopyTargetCountText));
        OnPropertyChanged(nameof(CopyTargetConfirmText));
        OnPropertyChanged(nameof(CanConfirmCopy));
    }

    [RelayCommand]
    private void CloseCopyTargets() => IsCopyTargetOpen = false;

    [RelayCommand]
    private void ToggleCopyTarget(ShelfTabVm? tab)
    {
        if (!IsCopyTargetOpen || tab is null || tab.IsAllBooks || tab.Id == CurrentShelfId) return;
        long id = tab.Id!.Value;
        if (_copyTargetIds.Add(id))
            tab.IsCopyTargetSelected = true;
        else
        {
            _copyTargetIds.Remove(id);
            tab.IsCopyTargetSelected = false;
        }
        OnPropertyChanged(nameof(CopyTargetSelectedCount));
        OnPropertyChanged(nameof(CopyTargetCountText));
        OnPropertyChanged(nameof(CopyTargetConfirmText));
        OnPropertyChanged(nameof(CanConfirmCopy));
    }

    private void ClearCopyTargetSelection()
    {
        _copyTargetIds.Clear();
        foreach (var tab in CopyTargetTabs)
            tab.IsCopyTargetSelected = false;
        OnPropertyChanged(nameof(CopyTargetSelectedCount));
        OnPropertyChanged(nameof(CopyTargetCountText));
        OnPropertyChanged(nameof(CopyTargetConfirmText));
        OnPropertyChanged(nameof(CanConfirmCopy));
    }

    [RelayCommand]
    private void ConfirmCopyBooks()
    {
        if (!IsCopyTargetOpen || _copyTargetIds.Count == 0 || _selectedBookIds.Count == 0) return;
        var bookIds = _selectedBookIds.ToList();
        var targetIds = _copyTargetIds.ToList();
        int firstIndex = FirstSelectedIndex();
        IsBookBatchMode = false; // 自动退出多选模式并清空勾选
        PendingBookBatchCopy = CopyBooksAsync(bookIds, targetIds, firstIndex);
    }

    private async Task CopyBooksAsync(List<long> bookIds, List<long> targetIds, int firstIndex)
    {
        int skipped = 0;
        try
        {
            foreach (long shelfId in targetIds)
                foreach (long bookId in bookIds)
                    if (!await _library.AddBookToShelfAsync(shelfId, bookId))
                        skipped++;

            await RefreshAsync();
            string suffix = skipped > 0 ? $"（跳过 {skipped} 项已存在）" : string.Empty;
            _messenger.Send(new Messages.Toast(
                $"已将 {bookIds.Count} 本书复制到 {targetIds.Count} 个书架{suffix}"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, new ShelfBookFocusHint(bookIds[0], firstIndex));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("CopyBooksBatch", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    [RelayCommand]
    private void RemoveSelectedBooks()
    {
        if (!CanRemoveSelectedBooks || CurrentShelfId is not { } shelfId) return;
        var bookIds = _selectedBookIds.ToList();
        string shelfName = CurrentShelfName;
        int firstIndex = FirstSelectedIndex();
        IsBookBatchMode = false;
        PendingBookBatchRemoval = RemoveBooksAsync(bookIds, shelfId, shelfName, firstIndex);
    }

    private async Task RemoveBooksAsync(List<long> bookIds, long shelfId, string shelfName, int firstIndex)
    {
        try
        {
            foreach (long bookId in bookIds)
                await _library.RemoveBookFromShelfAsync(shelfId, bookId);
            await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已将 {bookIds.Count} 本书移出「{shelfName}」"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, new ShelfBookFocusHint(bookIds[0], firstIndex));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("RemoveBooksBatch", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    [RelayCommand]
    private void DeleteSelectedBooks()
    {
        if (!CanDeleteSelectedBooks) return;
        var ids = _selectedBookIds.ToList();
        int count = ids.Count;
        int firstIndex = FirstSelectedIndex();
        string firstTitle = DisplayTitle(Books.FirstOrDefault(b => b.Book.Id == ids[0])?.Book.Title ?? string.Empty);
        string summary = count <= 3
            ? string.Join("、", ids.Select(id => $"《{DisplayTitle(Books.FirstOrDefault(b => b.Book.Id == id)?.Book.Title ?? string.Empty)}》"))
            : $"《{firstTitle}》等 {count} 本";

        ClosePopups();
        _messenger.Send(new Messages.Confirm(
            $"从书库删除选中的 {count} 本书？",
            $"{summary}的阅读进度、书签和章节缓存会一并删除，原 TXT 文件不受影响。此操作不可恢复。",
            "删除",
            () =>
            {
                IsBookBatchMode = false;
                PendingBookBatchDeletion = DeleteBooksAsync(ids, firstIndex);
            },
            () => RaiseFocus(ShelfFocusTarget.BookBatchDeleteButton)));
    }

    private async Task DeleteBooksAsync(List<long> bookIds, int firstIndex)
    {
        try
        {
            foreach (long bookId in bookIds)
                await _library.RemoveFromShelfAsync(bookId);
            await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已从书库删除 {bookIds.Count} 本书"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, new ShelfBookFocusHint(bookIds[0], firstIndex));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("DeleteBooksBatch", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    /// <summary>从复制目标弹层新建书架：成功后把当前勾选的书一并加入并退出多选。</summary>
    [RelayCommand]
    private void OpenNewShelfFromCopyTargets()
    {
        if (!IsCopyTargetOpen) return;
        IsCopyTargetOpen = false;
        _nameDialogMode = ShelfNameDialogMode.CreateFromBookBatch;
        ShelfNameDialog = new ShelfNameDialogVm
        {
            Title = "新建书架",
            ConfirmText = "新建",
            Description = $"新建后会把选中的 {BookBatchSelectedCount} 本书加入该书架。",
        };
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));
        RaiseFocus(ShelfFocusTarget.ShelfNameInput);
    }

    private int FirstSelectedIndex()
    {
        for (int i = 0; i < Books.Count; i++)
            if (_selectedBookIds.Contains(Books[i].Book.Id)) return i;
        return 0;
    }
}

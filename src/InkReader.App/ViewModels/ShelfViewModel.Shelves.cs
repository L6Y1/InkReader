using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InkReader.App.Services;
using InkReader.Data.Models;
using InkReader.Data.Repositories;

namespace InkReader.App.ViewModels;

/// <summary>
/// 多书架管理、排序持久化、书籍归属与命名对话框。
/// 与 <c>ShelfViewModel.cs</c> 共同组成书架视图模型，视图代码后置只处理视觉与焦点。
/// </summary>
public partial class ShelfViewModel
{
    private enum ShelfNameDialogMode
    {
        CreateFromTab,
        CreateFromBook,
        CreateFromBookBatch,
        Rename,
    }

    private readonly Dictionary<string, ShelfSort> _sorts = [];
    private ShelfNameDialogMode _nameDialogMode;
    private long? _nameDialogShelfId;
    private long _nameDialogBookId;
    private int _nameDialogBookIndex;
    private ShelfItemVm? _menuBook;
    private int _menuBookIndex;
    private long? _shelfMenuTargetId;

    public long? ShelfMenuTargetId => _shelfMenuTargetId;

    public string ShelfMenuTargetName => _shelfMenuTargetId is { } id
        ? ShelfTabs.FirstOrDefault(t => t.Id == id)?.Name ?? string.Empty
        : string.Empty;

    public ShelfNameDialogVm? ShelfNameDialog { get; private set; }
    public bool IsShelfNameDialogOpen => ShelfNameDialog is not null;

    /// <summary>确认框触发的异步写操作，供测试与探针对齐时序。</summary>
    public Task? PendingShelfDeletion { get; private set; }
    public Task? PendingBookDeletion { get; private set; }

    public ShelfItemVm? MenuBook => _menuBook;
    public ObservableCollection<ShelfMembershipVm> BookMenuShelves { get; } = [];

    public bool ShowRemoveFromCurrentShelf => _menuBook is not null && CurrentShelfId is { } id
        && BookMenuShelves.Any(s => s.ShelfId == id && s.IsMember);

    public string RemoveFromCurrentShelfText => CurrentShelfId is not null
        ? $"移出「{CurrentShelfName}」"
        : string.Empty;

    // ---- 书架列表与当前上下文 ----

    internal async Task LoadShelvesAsync()
    {
        var shelves = await _library.ListShelvesAsync();
        SyncShelfTabs(shelves);
    }

    private void SyncShelfTabs(List<ShelfRecord> shelves)
    {
        if (ShelfTabs.Count == 0 || ShelfTabs[0].Id is not null)
            ShelfTabs.Insert(0, new ShelfTabVm(null, ShelfRepository.AllBooksName));

        for (int i = ShelfTabs.Count - 1; i >= 1; i--)
            if (!shelves.Any(s => s.Id == ShelfTabs[i].Id))
                ShelfTabs.RemoveAt(i);

        for (int i = 0; i < shelves.Count; i++)
        {
            var shelf = shelves[i];
            int target = i + 1;
            int existing = -1;
            for (int j = 1; j < ShelfTabs.Count; j++)
                if (ShelfTabs[j].Id == shelf.Id) { existing = j; break; }

            if (existing == target)
            {
                if (ShelfTabs[target].Name != shelf.Name)
                    ShelfTabs[target] = new ShelfTabVm(shelf.Id, shelf.Name);
            }
            else
            {
                var tab = existing >= 0 && ShelfTabs[existing].Name == shelf.Name
                    ? ShelfTabs[existing]
                    : new ShelfTabVm(shelf.Id, shelf.Name);
                if (existing >= 0) ShelfTabs.RemoveAt(existing);
                ShelfTabs.Insert(target, tab);
            }
        }

        NotifyCurrentShelf();
    }

    private void NotifyCurrentShelf()
    {
        foreach (var tab in ShelfTabs)
            tab.IsSelected = tab.Id == CurrentShelfId;
        OnPropertyChanged(nameof(CurrentShelfName));
        OnPropertyChanged(nameof(IsCustomShelfCurrent));
        OnPropertyChanged(nameof(ShelfMenuTargetName));
        OnPropertyChanged(nameof(RemoveFromCurrentShelfText));
        OnPropertyChanged(nameof(ShowRemoveFromCurrentShelf));
        OnPropertyChanged(nameof(MoreShelfTabs));
        OnPropertyChanged(nameof(MoreShelfTotalCount));
        OnPropertyChanged(nameof(MoreShelvesTitle));
        OnPropertyChanged(nameof(BatchSelectedCount));
        OnPropertyChanged(nameof(BatchDeleteText));
        OnPropertyChanged(nameof(BookBatchRemoveText));
        OnPropertyChanged(nameof(CopyTargetTabs));
        if (IsImportEmpty)
            EmptyText = CurrentShelfId is null
                ? "书架还是空的，导入一本 TXT 开始阅读"
                : $"「{CurrentShelfName}」里还没有书，导入一本 TXT 开始阅读";
    }

    /// <summary>切换书架：清空搜索、恢复该书架排序、关闭浮层；点击当前已选书架为空操作。</summary>
    public async Task SelectShelfAsync(long? shelfId)
    {
        if (shelfId == CurrentShelfId) return;
        if (shelfId is not null && ShelfTabs.All(t => t.Id != shelfId))
            await LoadShelvesAsync();
        await SelectShelfCoreAsync(shelfId, closePopups: true);
        RaiseFocus(ShelfFocusTarget.CurrentTab, shelfId);
    }

    private async Task SelectShelfCoreAsync(long? shelfId, bool closePopups)
    {
        if (closePopups) ClosePopups();
        IsBookBatchMode = false;
        CurrentShelfId = shelfId;
        Filter = string.Empty;
        ApplyCurrentSort();
        ApplyCurrentCardWidth();
        NotifyCurrentShelf();
        _entries = await _library.GetShelfEntriesAsync(CurrentShelfId);
        SortEntries();
        ApplyFilter();
        UpdateContinueCard();
    }

    [RelayCommand]
    private Task SelectShelfTabAsync(ShelfTabVm? tab)
        => tab is null ? Task.CompletedTask : SelectShelfAsync(tab.Id);

    // ---- 排序与持久化 ----

    private static string SortKey(long? shelfId) => shelfId?.ToString() ?? "all";

    private ShelfSort GetSortFor(long? shelfId)
        => _sorts.TryGetValue(SortKey(shelfId), out var sort) ? sort : ShelfSort.Default;

    private async Task LoadSortsAsync()
    {
        _sorts.Clear();
        string? raw = _store is null ? null : await _store.GetSettingAsync<string>(SettingsStore.KeyShelfSorts);
        if (string.IsNullOrWhiteSpace(raw)) return;
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(raw);
            if (map is null) return;
            foreach (var (key, value) in map)
                if (key == "all" || long.TryParse(key, out _))
                    _sorts[key] = ShelfSort.FromStorage(value);
        }
        catch (JsonException)
        {
            // 损坏配置回退默认排序，不阻塞启动
        }
    }

    private Task SaveSortsAsync()
    {
        if (_store is null) return Task.CompletedTask;
        var valid = new Dictionary<string, string> { ["all"] = GetSortFor(null).ToStorage() };
        foreach (var tab in ShelfTabs)
            if (tab.Id is { } id) valid[id.ToString()] = GetSortFor(id).ToStorage();
        return SaveSafelyAsync(_store, SettingsStore.KeyShelfSorts, JsonSerializer.Serialize(valid));
    }

    private static async Task SaveSafelyAsync(SettingsStore store, string key, string value)
    {
        try { await store.SaveAsync(key, value); }
        catch (Exception ex) { App.WriteCrashLog("ShelfSorts", ex); }
    }

    // ---- 书卡大小按书架持久化 ----

    private async Task LoadCardWidthsAsync()
    {
        _shelfCardWidths.Clear();
        string? raw = _store is null ? null : await _store.GetSettingAsync<string>(SettingsStore.KeyShelfCardWidths);
        if (string.IsNullOrWhiteSpace(raw)) return;
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, double>>(raw);
            if (map is null) return;
            foreach (var (key, value) in map)
            {
                if ((key == "all" || long.TryParse(key, out _)) && double.IsFinite(value))
                    _shelfCardWidths[key] = Math.Clamp(Math.Round(value), MinCardWidth, MaxCardWidth);
            }
        }
        catch (JsonException)
        {
            // 损坏配置回退默认大小，不阻塞启动
        }
    }

    private Task SaveCardWidthsAsync()
    {
        if (_store is null) return Task.CompletedTask;
        var valid = new Dictionary<string, double>
        {
            ["all"] = _shelfCardWidths.TryGetValue("all", out double allW) ? allW : DefaultCardWidth,
        };
        foreach (var tab in ShelfTabs)
        {
            if (tab.Id is { } id)
            {
                string key = id.ToString();
                if (_shelfCardWidths.TryGetValue(key, out double w))
                    valid[key] = w;
            }
        }
        return SaveSafelyAsync(_store, SettingsStore.KeyShelfCardWidths, JsonSerializer.Serialize(valid));
    }

    private void ApplyCurrentCardWidth()
    {
        double target = _shelfCardWidths.TryGetValue(SortKey(CurrentShelfId), out double w)
            ? w
            : DefaultCardWidth;
        _suppressCardWidthSave = true;
        try { CardWidth = target; }
        finally { _suppressCardWidthSave = false; }
    }

    private void ApplyCurrentSort()
    {
        CurrentSort = GetSortFor(CurrentShelfId);
        foreach (var option in SortFieldOptions)
            option.IsSelected = option.Field == CurrentSort.Field;
        OnPropertyChanged(nameof(CurrentSort));
        OnPropertyChanged(nameof(SortButtonText));
        OnPropertyChanged(nameof(IsSortAscending));
        OnPropertyChanged(nameof(IsSortDescending));
    }

    private void ChangeSort(ShelfSort next)
    {
        CurrentSort = next;
        _sorts[SortKey(CurrentShelfId)] = next;
        IsSortPopupOpen = false;
        ApplyCurrentSort();
        SortEntries();
        ApplyFilter();
        UpdateContinueCard();
        _ = SaveSortsAsync();
        RaiseFocus(ShelfFocusTarget.SortButton);
    }

    [RelayCommand]
    private void ToggleSortPopup()
    {
        if (IsAnyPopupOpen && !IsSortPopupOpen) ClosePopups();
        IsSortPopupOpen = !IsSortPopupOpen;
        if (!IsSortPopupOpen) RaiseFocus(ShelfFocusTarget.SortButton);
    }

    [RelayCommand]
    private void SelectSortField(ShelfSortField field)
    {
        if (IsSortPopupOpen)
            ChangeSort(new ShelfSort(field, ShelfSort.NaturalDirection(field)));
    }

    [RelayCommand]
    private void SelectSortDirection(ShelfSortDirection direction)
    {
        if (IsSortPopupOpen)
            ChangeSort(new ShelfSort(CurrentSort.Field, direction));
    }

    // ---- 弹层与菜单互斥 ----

    [RelayCommand]
    private void ClosePopups()
    {
        IsSortPopupOpen = false;
        IsCardSizePopupOpen = false;
        IsShelfMenuOpen = false;
        IsBookMenuOpen = false;
        IsBookSubmenuOpen = false;
        IsMoreShelvesOpen = false;
        IsCopyTargetOpen = false;
    }

    /// <summary>打开 / 关闭「更多书架」弹层；与其他浮层互斥。</summary>
    [RelayCommand]
    private void ToggleMoreShelves()
    {
        if (IsAnyPopupOpen && !IsMoreShelvesOpen) ClosePopups();
        IsMoreShelvesOpen = !IsMoreShelvesOpen;
        if (IsMoreShelvesOpen) MoreShelfFilter = string.Empty;
    }

    private void ClearBatchSelection()
    {
        IsMoreShelvesBatchMode = false;
        foreach (var tab in ShelfTabs)
            tab.IsBatchSelected = false;
        OnPropertyChanged(nameof(BatchSelectedCount));
        OnPropertyChanged(nameof(BatchDeleteText));
    }

    /// <summary>进入 / 退出批量删除模式；进入时清空旧勾选。</summary>
    [RelayCommand]
    private void ToggleMoreShelvesBatchMode()
    {
        if (IsMoreShelvesBatchMode)
        {
            ClearBatchSelection();
            return;
        }
        foreach (var tab in ShelfTabs)
            tab.IsBatchSelected = false;
        IsMoreShelvesBatchMode = true;
        OnPropertyChanged(nameof(BatchSelectedCount));
        OnPropertyChanged(nameof(BatchDeleteText));
    }

    [RelayCommand]
    private void CancelBatchMode() => ClearBatchSelection();

    [RelayCommand]
    private void ToggleBatchSelection(ShelfTabVm? tab)
    {
        if (!IsMoreShelvesBatchMode || tab is null || tab.IsAllBooks) return;
        tab.IsBatchSelected = !tab.IsBatchSelected;
        OnPropertyChanged(nameof(BatchSelectedCount));
        OnPropertyChanged(nameof(BatchDeleteText));
    }

    [RelayCommand]
    private void DeleteSelectedShelves()
    {
        if (!IsMoreShelvesBatchMode) return;
        var selected = ShelfTabs.Where(t => t.Id is not null && t.IsBatchSelected).ToList();
        if (selected.Count == 0) return;

        var ids = selected.Select(t => t.Id!.Value).ToList();
        var names = selected.Select(t => t.Name).ToList();
        string body = ids.Count == 1
            ? $"书架删除后不可恢复；其中的书籍仍会保留在「全部书籍」和其他所属书架，阅读进度与书签不变。"
            : $"这 {ids.Count} 个书架删除后不可恢复；其中的书籍仍会保留在「全部书籍」和其他所属书架，阅读进度与书签不变。";
        ClosePopups();
        _messenger.Send(new Messages.Confirm(
            $"删除选中的 {ids.Count} 个书架？",
            body,
            "删除书架",
            () => PendingBatchDeletion = DeleteSelectedShelvesAsync(ids, names),
            () => RaiseFocus(ShelfFocusTarget.MoreShelvesButton)));
    }

    private async Task DeleteSelectedShelvesAsync(List<long> ids, List<string> names)
    {
        bool wasCurrent = CurrentShelfId is { } current && ids.Contains(current);
        try
        {
            foreach (long id in ids)
                await _library.DeleteShelfAsync(id);
            IsMoreShelvesOpen = false;
            ClearBatchSelection();
            await LoadShelvesAsync();
            if (wasCurrent)
                await SelectShelfCoreAsync(null, closePopups: true);
            else
                await RefreshAsync();
            string toast = names.Count == 1
                ? $"已删除书架「{names[0]}」"
                : $"已删除 {names.Count} 个书架";
            _messenger.Send(new Messages.Toast(toast));
            RaiseFocus(wasCurrent ? ShelfFocusTarget.CurrentTab : ShelfFocusTarget.MoreShelvesButton);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("DeleteShelves", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    /// <summary>从标题后的 ⋯ 打开当前书架管理菜单；从标签右键打开目标标签的菜单。</summary>
    [RelayCommand]
    private void OpenShelfMenu(ShelfTabVm? tab)
    {
        if (tab is not null && tab.IsAllBooks) return;
        long? targetId = tab is null ? CurrentShelfId : tab.Id;
        if (targetId is null) return;
        ClosePopups();
        _shelfMenuTargetId = targetId;
        OnPropertyChanged(nameof(ShelfMenuTargetId));
        OnPropertyChanged(nameof(ShelfMenuTargetName));
        IsShelfMenuOpen = true;
    }

    [RelayCommand]
    private void OpenRenameShelfDialog()
    {
        if (_shelfMenuTargetId is not { } shelfId) return;
        var shelf = ShelfTabs.FirstOrDefault(t => t.Id == shelfId);
        if (shelf is null || shelf.IsAllBooks) return;
        ClosePopups();
        _nameDialogMode = ShelfNameDialogMode.Rename;
        _nameDialogShelfId = shelfId;
        ShelfNameDialog = new ShelfNameDialogVm
        {
            Title = "重命名书架",
            ConfirmText = "保存",
            Name = shelf.Name,
        };
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));
        RaiseFocus(ShelfFocusTarget.ShelfNameInput);
    }

    [RelayCommand]
    private void OpenNewShelfDialog()
    {
        ClosePopups();
        _nameDialogMode = ShelfNameDialogMode.CreateFromTab;
        _nameDialogShelfId = null;
        ShelfNameDialog = new ShelfNameDialogVm { Title = "新建书架", ConfirmText = "新建" };
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));
        RaiseFocus(ShelfFocusTarget.ShelfNameInput);
    }

    private void OpenNewShelfFromBookDialog()
    {
        if (_menuBook is null) return;
        ClosePopups();
        _nameDialogMode = ShelfNameDialogMode.CreateFromBook;
        _nameDialogBookId = _menuBook.Book.Id;
        _nameDialogBookIndex = _menuBookIndex;
        ShelfNameDialog = new ShelfNameDialogVm
        {
            Title = "新建书架",
            ConfirmText = "新建",
            Description = $"新建后会把《{DisplayTitle(_menuBook.Book.Title)}》加入该书架。",
        };
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));
        RaiseFocus(ShelfFocusTarget.ShelfNameInput);
    }

    [RelayCommand]
    private void CancelShelfNameDialog()
    {
        if (ShelfNameDialog is null) return;
        ShelfNameDialog = null;
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));

        switch (_nameDialogMode)
        {
            case ShelfNameDialogMode.Rename:
                var target = _nameDialogShelfId;
                RaiseFocus(ShelfFocusTarget.CurrentTab, target);
                break;
            case ShelfNameDialogMode.CreateFromBook:
                RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor,
                    new ShelfBookFocusHint(_nameDialogBookId, _nameDialogBookIndex));
                break;
            case ShelfNameDialogMode.CreateFromBookBatch:
                RaiseFocus(ShelfFocusTarget.BookBatchCopyButton);
                break;
            default:
                RaiseFocus(ShelfFocusTarget.NewShelfButton);
                break;
        }
    }

    [RelayCommand]
    private async Task SubmitShelfNameAsync()
    {
        if (ShelfNameDialog is { } dialog)
        {
            string trimmed = dialog.Name.Trim();
            string? error = await _library.ValidateShelfNameAsync(trimmed,
                _nameDialogMode == ShelfNameDialogMode.Rename ? _nameDialogShelfId : null);
            if (error is not null)
            {
                dialog.ErrorText = error;
                RaiseFocus(ShelfFocusTarget.ShelfNameInput);
                return;
            }

            try
            {
                if (_nameDialogMode == ShelfNameDialogMode.Rename)
                    await FinishRenameShelfAsync(trimmed);
                else
                    await FinishCreateShelfAsync(trimmed);
            }
            catch (Exception ex)
            {
                App.WriteCrashLog("ShelfNameDialog", ex);
                dialog.ErrorText = "保存失败，请重试";
                RaiseFocus(ShelfFocusTarget.ShelfNameInput);
            }
        }
    }

    private async Task FinishCreateShelfAsync(string name)
    {
        var shelf = await _library.CreateShelfAsync(name);
        ShelfNameDialog = null;
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));
        await LoadShelvesAsync();

        if (_nameDialogMode == ShelfNameDialogMode.CreateFromBookBatch)
        {
            var ids = _selectedBookIds.ToList();
            int firstIndex = FirstSelectedIndex();
            foreach (long bookId in ids)
                await _library.AddBookToShelfAsync(shelf.Id, bookId);
            IsBookBatchMode = false;
            await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已新建书架「{shelf.Name}」并加入 {ids.Count} 本书"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, new ShelfBookFocusHint(ids[0], firstIndex));
        }
        else if (_nameDialogMode == ShelfNameDialogMode.CreateFromBook && _menuBook is { } book)
        {
            await _library.AddBookToShelfAsync(shelf.Id, book.Book.Id);
            await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已新建书架「{shelf.Name}」并加入《{DisplayTitle(book.Book.Title)}》"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor,
                new ShelfBookFocusHint(book.Book.Id, _nameDialogBookIndex));
        }
        else
        {
            await SelectShelfAsync(shelf.Id);
            _messenger.Send(new Messages.Toast($"已新建书架「{shelf.Name}」"));
            RaiseFocus(ShelfFocusTarget.CurrentTab, shelf.Id);
        }
    }

    private async Task FinishRenameShelfAsync(string name)
    {
        long shelfId = _nameDialogShelfId ?? 0;
        var current = ShelfTabs.FirstOrDefault(t => t.Id == shelfId);
        ShelfNameDialog = null;
        OnPropertyChanged(nameof(ShelfNameDialog));
        OnPropertyChanged(nameof(IsShelfNameDialogOpen));
        if (current is null || string.Equals(current.Name, name, StringComparison.Ordinal))
        {
            RaiseFocus(ShelfFocusTarget.CurrentTab, shelfId);
            return;
        }

        var renamed = await _library.RenameShelfAsync(shelfId, name);
        await LoadShelvesAsync();
        await RefreshAsync();
        if (renamed is not null)
            _messenger.Send(new Messages.Toast($"书架已重命名为「{renamed.Name}」"));
        RaiseFocus(ShelfFocusTarget.CurrentTab, shelfId);
    }

    [RelayCommand]
    private void RequestDeleteShelf()
    {
        if (_shelfMenuTargetId is not { } shelfId) return;
        var shelf = ShelfTabs.FirstOrDefault(t => t.Id == shelfId);
        if (shelf is null || shelf.IsAllBooks) return;

        long target = shelfId;
        string name = shelf.Name;
        ClosePopups();
        _ = DeleteShelfWithConfirmAsync(target, name);
    }

    private async Task DeleteShelfWithConfirmAsync(long shelfId, string name)
    {
        int count;
        try { count = await _library.CountBooksInShelfAsync(shelfId); }
        catch (Exception ex)
        {
            App.WriteCrashLog("DeleteShelf", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
            return;
        }

        string body = count > 0
            ? $"书架删除后不可恢复；其中的 {count} 本书仍会保留在「全部书籍」和其他所属书架，阅读进度与书签不变。"
            : "书架删除后不可恢复；不会影响任何书籍和阅读数据。";
        long? nextFocusId = AdjacentShelfId(shelfId);
        _messenger.Send(new Messages.Confirm(
            $"删除书架「{name}」？",
            body,
            "删除书架",
            () => PendingShelfDeletion = DeleteShelfAsync(shelfId, name),
            () => RaiseFocus(ShelfFocusTarget.CurrentTab, nextFocusId)));
    }

    private long? AdjacentShelfId(long shelfId)
    {
        var ids = ShelfTabs.Where(t => t.Id is not null).Select(t => t.Id!.Value).ToList();
        int index = ids.IndexOf(shelfId);
        if (index < 0) return null;
        if (index + 1 < ids.Count) return ids[index + 1];
        if (index - 1 >= 0) return ids[index - 1];
        return null;
    }

    private async Task DeleteShelfAsync(long shelfId, string name)
    {
        bool wasCurrent = CurrentShelfId == shelfId;
        long? nextFocusId = AdjacentShelfId(shelfId);
        try
        {
            await _library.DeleteShelfAsync(shelfId);
            await LoadShelvesAsync();
            if (wasCurrent)
                await SelectShelfCoreAsync(null, closePopups: true);
            else
                await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已删除书架「{name}」"));
            RaiseFocus(ShelfFocusTarget.CurrentTab, wasCurrent ? null : nextFocusId);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("DeleteShelf", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    // ---- 书籍菜单与归属 ----

    [RelayCommand]
    private async Task OpenBookMenuAsync(ShelfItemVm? vm)
    {
        _menuBook = vm;
        _menuBookIndex = vm is null ? -1 : Books.IndexOf(vm);
        if (vm is not null) await LoadShelvesAsync();
        BookMenuShelves.Clear();
        if (vm is not null)
        {
            var ids = await _library.GetShelfIdsForBookAsync(vm.Book.Id);
            foreach (var shelf in ShelfTabs)
                if (shelf.Id is { } id)
                    BookMenuShelves.Add(new ShelfMembershipVm(id, shelf.Name, ids.Contains(id)));
        }
        OnPropertyChanged(nameof(MenuBook));
        OnPropertyChanged(nameof(ShowRemoveFromCurrentShelf));
        OnPropertyChanged(nameof(RemoveFromCurrentShelfText));
        if (vm is not null)
        {
            ClosePopups();
            IsBookMenuOpen = true;
        }
    }

    [RelayCommand]
    private void OpenNewShelfFromBook() => OpenNewShelfFromBookDialog();

    [RelayCommand]
    private async Task ToggleBookShelfAsync(long shelfId)
    {
        if (_menuBook is not { } book) return;
        var membership = BookMenuShelves.FirstOrDefault(s => s.ShelfId == shelfId);
        if (membership is null) return;
        string shelfName = membership.Name;
        string title = DisplayTitle(book.Book.Title);
        int index = _menuBookIndex;
        try
        {
            if (membership.IsMember)
            {
                await _library.RemoveBookFromShelfAsync(shelfId, book.Book.Id);
                _messenger.Send(new Messages.Toast($"已将《{title}》移出「{shelfName}」"));
            }
            else
            {
                await _library.AddBookToShelfAsync(shelfId, book.Book.Id);
                _messenger.Send(new Messages.Toast($"已将《{title}》加入「{shelfName}」"));
            }
            ClosePopups();
            await RefreshAsync();
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, new ShelfBookFocusHint(book.Book.Id, index));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("BookShelfMembership", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    [RelayCommand]
    private async Task RemoveFromCurrentShelfAsync(ShelfItemVm? vm)
    {
        if (vm is null || CurrentShelfId is not { } shelfId) return;
        int index = Books.IndexOf(vm);
        string name = CurrentShelfName;
        string title = DisplayTitle(vm.Book.Title);
        try
        {
            await _library.RemoveBookFromShelfAsync(shelfId, vm.Book.Id);
            ClosePopups();
            await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已将《{title}》移出「{name}」"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, new ShelfBookFocusHint(vm.Book.Id, index));
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("RemoveFromShelf", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }

    [RelayCommand]
    private void DeleteBook(ShelfItemVm? vm)
    {
        if (vm is null) return;
        string title = DisplayTitle(vm.Book.Title);
        int index = Books.IndexOf(vm);
        var hint = new ShelfBookFocusHint(vm.Book.Id, index);
        ClosePopups();
        _messenger.Send(new Messages.Confirm(
            $"从书库删除《{title}》？",
            "这本书的阅读进度、书签和章节缓存会一并删除，原 TXT 文件不受影响。此操作不可恢复。",
            "删除",
            () => PendingBookDeletion = DeleteBookAsync(vm.Book.Id, title, hint),
            () => RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, hint)));
    }

    private async Task DeleteBookAsync(long bookId, string title, ShelfBookFocusHint hint)
    {
        try
        {
            await _library.RemoveFromShelfAsync(bookId);
            await RefreshAsync();
            _messenger.Send(new Messages.Toast($"已从书库删除《{title}》"));
            RaiseFocus(ShelfFocusTarget.BookCardOrNeighbor, hint);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog("DeleteBook", ex);
            _messenger.Send(new Messages.Toast("操作失败，请重试"));
        }
    }
}

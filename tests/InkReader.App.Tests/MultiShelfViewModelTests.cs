using InkReader.App.Services;
using InkReader.App.ViewModels;
using InkReader.Data;
using InkReader.Data.Models;
using Microsoft.Data.Sqlite;
using Xunit;

namespace InkReader.App.Tests;

/// <summary>多书架视图模型：书架管理、排序口径与持久化、当前书架上下文、归属与确认。</summary>
public sealed class MultiShelfViewModelTests : IDisposable
{
    private sealed class NoPickDialog : IDialogService
    {
        public IReadOnlyList<string> PickTxtFiles() => [];
    }

    private readonly TestHost _host = TestHost.CreateAsync().GetAwaiter().GetResult();

    public void Dispose() => _host.Dispose();

    private ShelfViewModel CreateShelf(SettingsStore? store = null)
        => new(_host.Library, new NoPickDialog(), _host.Messenger, store ?? _host.CreateStore());

    private async Task<(long A, long B, long C)> SeedThreeAsync()
    {
        string a = _host.WriteBook("甲书", 3);
        string b = _host.WriteBook("乙书", 3);
        string c = _host.WriteBook("丙书", 3);
        var (_, idA, _) = await _host.Library.OpenBookAsync(a);
        var (_, idB, _) = await _host.Library.OpenBookAsync(b);
        var (_, idC, _) = await _host.Library.OpenBookAsync(c);
        await _host.Library.SaveProgressAsync(idA, new ProgressSnapshot(1, 10, 40, DateTimeOffset.Now));
        await _host.Library.SaveProgressAsync(idB, new ProgressSnapshot(1, 10, 80, DateTimeOffset.Now));
        return (idA, idB, idC);
    }

    [Fact]
    public async Task InitialState_AllBooksSelected_DefaultSortAndEmptyState()
    {
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        Assert.Null(shelf.CurrentShelfId);
        Assert.Equal("全部书籍", shelf.CurrentShelfName);
        Assert.False(shelf.IsCustomShelfCurrent);
        Assert.Equal(ShelfSort.Default, shelf.CurrentSort);
        Assert.Equal("排序：最近阅读 · 降序", shelf.SortButtonText);
        Assert.Single(shelf.ShelfTabs);
        Assert.Equal("全部书籍", shelf.ShelfTabs[0].Name);
        Assert.True(shelf.ShelfTabs[0].IsSelected);
        Assert.True(shelf.IsImportEmpty);
        Assert.Equal("书架还是空的，导入一本 TXT 开始阅读", shelf.EmptyText);
        Assert.False(shelf.IsNoMatch);
    }

    [Theory]
    [InlineData("   ", "请输入书架名称")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaa", "书架名称不能超过 20 个字")]
    [InlineData("全部书籍", "「全部书籍」是内置名称，请换一个名称")]
    public async Task CreateShelf_RejectsInvalidNames(string name, string expectedError)
    {
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.OpenNewShelfDialogCommand.Execute(null);
        shelf.ShelfNameDialog!.Name = name;
        await shelf.SubmitShelfNameCommand.ExecuteAsync(null);

        Assert.True(shelf.IsShelfNameDialogOpen);
        Assert.Equal(expectedError, shelf.ShelfNameDialog.ErrorText);
        Assert.Empty(await _host.Library.ListShelvesAsync());
    }

    [Fact]
    public async Task CreateRenameAndDeleteShelf_FullLifecycle()
    {
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        shelf.OpenNewShelfDialogCommand.Execute(null);
        shelf.ShelfNameDialog!.Name = "夜读";
        await shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        Assert.False(shelf.IsShelfNameDialogOpen);

        var created = Assert.Single(shelf.ShelfTabs, t => t.Id is not null);
        Assert.Equal("夜读", created.Name);
        Assert.Equal(created.Id, shelf.CurrentShelfId);
        Assert.Contains("已新建书架「夜读」", _host.Toasts);

        // 重名（忽略拉丁字母大小写）与内置名之外的合法重命名
        shelf.OpenShelfMenuCommand.Execute(created);
        shelf.OpenRenameShelfDialogCommand.Execute(null);
        shelf.ShelfNameDialog!.Name = " yueDu ";
        await shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        Assert.Equal("yueDu", shelf.ShelfTabs.Single(t => t.Id == created.Id).Name);
        Assert.Contains("书架已重命名为「yueDu」", _host.Toasts);

        // 删除当前书架：先取消，再确认；确认后回到「全部书籍」
        shelf.OpenShelfMenuCommand.Execute(shelf.ShelfTabs.Single(t => t.Id == created.Id));
        shelf.RequestDeleteShelfCommand.Execute(null);
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("删除书架「yueDu」？", confirm.Title);
        Assert.Contains("不会影响任何书籍和阅读数据", confirm.Body);
        Assert.Single(await _host.Library.ListShelvesAsync()); // 未确认前不删除

        _host.AcceptLastConfirm();
        await shelf.PendingShelfDeletion!;
        Assert.Null(shelf.CurrentShelfId);
        Assert.Equal("全部书籍", shelf.CurrentShelfName);
        Assert.Contains("已删除书架「yueDu」", _host.Toasts);
    }

    [Fact]
    public async Task DeleteCurrentShelfViaConfirm_FallsBackToAllBooks()
    {
        var shelf = CreateShelf();
        await shelf.RefreshAsync();
        shelf.OpenNewShelfDialogCommand.Execute(null);
        shelf.ShelfNameDialog!.Name = "夜读";
        await shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        long id = shelf.CurrentShelfId!.Value;

        shelf.OpenShelfMenuCommand.Execute(shelf.ShelfTabs.Single(t => t.Id == id));
        shelf.RequestDeleteShelfCommand.Execute(null);
        _host.AcceptLastConfirm();
        await shelf.PendingShelfDeletion!;

        Assert.Null(shelf.CurrentShelfId);
        Assert.Equal("全部书籍", shelf.CurrentShelfName);
        Assert.Single(shelf.ShelfTabs);
    }

    [Fact]
    public async Task Sort_FiveFieldsDirectionsNaturalDefaultAndPerShelfPersistence()
    {
        await SeedThreeAsync();
        var store = _host.CreateStore();
        var shelf = CreateShelf(store);
        await shelf.RefreshAsync();

        // 书名自然默认升序，其余降序
        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortFieldCommand.Execute(ShelfSortField.Title);
        Assert.Equal(new ShelfSort(ShelfSortField.Title, ShelfSortDirection.Ascending), shelf.CurrentSort);
        // 中文区域规则按拼音：丙(bing) < 甲(jia) < 乙(yi)
        Assert.Equal("丙书,甲书,乙书", string.Join(',', shelf.Books.Select(b => b.Title)));

        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortDirectionCommand.Execute(ShelfSortDirection.Descending);
        Assert.Equal(new ShelfSort(ShelfSortField.Title, ShelfSortDirection.Descending), shelf.CurrentSort);
        Assert.Equal("乙书,甲书,丙书", string.Join(',', shelf.Books.Select(b => b.Title)));

        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortFieldCommand.Execute(ShelfSortField.WordCount);
        Assert.Equal(new ShelfSort(ShelfSortField.WordCount, ShelfSortDirection.Descending), shelf.CurrentSort);

        // 新建一个自定义书架，独立排序
        shelf.OpenNewShelfDialogCommand.Execute(null);
        shelf.ShelfNameDialog!.Name = "夜读";
        await shelf.SubmitShelfNameCommand.ExecuteAsync(null);
        long customId = shelf.CurrentShelfId!.Value;
        Assert.Equal(ShelfSort.Default, shelf.CurrentSort);

        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortFieldCommand.Execute(ShelfSortField.Progress);
        Assert.Equal(new ShelfSort(ShelfSortField.Progress, ShelfSortDirection.Descending), shelf.CurrentSort);

        await shelf.SelectShelfAsync(null);
        Assert.Equal(new ShelfSort(ShelfSortField.WordCount, ShelfSortDirection.Descending), shelf.CurrentSort);
        await shelf.SelectShelfAsync(customId);
        Assert.Equal(new ShelfSort(ShelfSortField.Progress, ShelfSortDirection.Descending), shelf.CurrentSort);

        // 重启后仍保留各书架排序
        var restarted = CreateShelf(store);
        await restarted.RefreshAsync();
        Assert.Equal(new ShelfSort(ShelfSortField.WordCount, ShelfSortDirection.Descending), restarted.CurrentSort);
        await restarted.SelectShelfAsync(customId);
        Assert.Equal(new ShelfSort(ShelfSortField.Progress, ShelfSortDirection.Descending), restarted.CurrentSort);
    }

    [Fact]
    public async Task Sort_LastReadNullsAlwaysLast_AddedAtUsesMembershipTime()
    {
        var (_, idB, idC) = await SeedThreeAsync();
        // 丙书模拟从未打开过的未读状态（last_read_at 为空）
        using (var db = new AppDatabase(Path.Combine(_host.Dir, "test.db")))
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE book SET last_read_at = NULL WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", idC);
            cmd.ExecuteNonQuery();
        }
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        var custom = await _host.Library.CreateShelfAsync("旧梦");
        await _host.Library.AddBookToShelfAsync(custom.Id, idC); // 后加入
        await Task.Delay(5);
        await _host.Library.AddBookToShelfAsync(custom.Id, idB); // 先加入但已有阅读时间
        await shelf.SelectShelfAsync(custom.Id);

        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortFieldCommand.Execute(ShelfSortField.AddedAt);
        Assert.Equal(new[] { idB, idC }, shelf.Books.Select(b => b.Book.Id));
        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortDirectionCommand.Execute(ShelfSortDirection.Ascending);
        Assert.Equal(new[] { idC, idB }, shelf.Books.Select(b => b.Book.Id));

        // 无 last_read_at 的书（丙书）在最近阅读升 / 降序下都排在最后
        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortFieldCommand.Execute(ShelfSortField.LastRead);
        Assert.Equal(idB, shelf.Books[0].Book.Id);
        Assert.Equal(idC, shelf.Books[^1].Book.Id);
        shelf.ToggleSortPopupCommand.Execute(null);
        shelf.SelectSortDirectionCommand.Execute(ShelfSortDirection.Ascending);
        Assert.Equal(idC, shelf.Books[^1].Book.Id);
    }

    [Fact]
    public async Task FilterAndContinueCard_AreScopedToCurrentShelf_AndSwitchClearsSearch()
    {
        var (idA, _, idC) = await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        Assert.Equal("乙书", shelf.Continue!.Title); // 最近阅读的 80% 在读图书
        shelf.Filter = "甲";
        Assert.False(shelf.IsEmpty);
        Assert.Equal("· 1 本", shelf.ShelfCountText);
        Assert.Null(shelf.Continue);
        Assert.False(shelf.IsNoMatch);

        shelf.Filter = "不存在";
        Assert.True(shelf.IsNoMatch);
        Assert.True(shelf.IsEmpty);
        Assert.False(shelf.IsImportEmpty);
        Assert.Equal("没有匹配的书籍", shelf.EmptyText);

        var custom = await _host.Library.CreateShelfAsync("夜读");
        await _host.Library.AddBookToShelfAsync(custom.Id, idA);
        await _host.Library.AddBookToShelfAsync(custom.Id, idC);
        await shelf.SelectShelfAsync(custom.Id);
        Assert.Equal(string.Empty, shelf.Filter);
        Assert.Equal("· 2 本", shelf.ShelfCountText);
        Assert.Equal("甲书", shelf.Continue!.Title);

        // 从自定义书架移出甲书后，继续阅读卡按剩余书籍重算（丙书无进度，隐藏）
        await shelf.OpenBookMenuCommand.ExecuteAsync(shelf.Books.Single(b => b.Book.Id == idA));
        await shelf.RemoveFromCurrentShelfCommand.ExecuteAsync(shelf.Books.Single(b => b.Book.Id == idA));
        Assert.Null(shelf.Continue);
        Assert.Equal("· 1 本", shelf.ShelfCountText);
        Assert.Contains("已将《甲书》移出「夜读」", _host.Toasts);
        Assert.Contains(await _host.Library.GetShelfAsync(), b => b.Id == idA); // 书仍在书库
        Assert.Equal(40, (await _host.Library.LoadProgressAsync(idA))!.Percent, 6);
    }

    [Fact]
    public async Task BookMembership_ToggleMultipleShelves_AndNewShelfFromBook()
    {
        var (idA, _, _) = await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        await shelf.OpenBookMenuCommand.ExecuteAsync(shelf.Books.Single(b => b.Book.Id == idA));
        shelf.OpenNewShelfFromBookCommand.Execute(null);
        Assert.Equal("新建后会把《甲书》加入该书架。", shelf.ShelfNameDialog!.Description);
        shelf.ShelfNameDialog.Name = "远行";
        await shelf.SubmitShelfNameCommand.ExecuteAsync(null);

        Assert.Null(shelf.CurrentShelfId); // 从书籍菜单进入不切换当前书架
        long newId = Assert.Single(await _host.Library.ListShelvesAsync()).Id;
        Assert.Contains(await _host.Library.GetShelfIdsForBookAsync(idA), id => id == newId);
        Assert.Contains("已新建书架「远行」并加入《甲书》", _host.Toasts);

        // 同一本书加入另一个书架，两个归属并存
        var other = await _host.Library.CreateShelfAsync("旧梦");
        await shelf.OpenBookMenuCommand.ExecuteAsync(shelf.Books.Single(b => b.Book.Id == idA));
        await shelf.ToggleBookShelfCommand.ExecuteAsync(other.Id);
        Assert.Equal(2, (await _host.Library.GetShelfIdsForBookAsync(idA)).Count);
        Assert.Contains("已将《甲书》加入「旧梦」", _host.Toasts);

        // 再次切换为取消归属，只影响该书架
        await shelf.OpenBookMenuCommand.ExecuteAsync(shelf.Books.Single(b => b.Book.Id == idA));
        await shelf.ToggleBookShelfCommand.ExecuteAsync(other.Id);
        Assert.Equal([newId], await _host.Library.GetShelfIdsForBookAsync(idA));
        Assert.Contains("已将《甲书》移出「旧梦」", _host.Toasts);
    }

    [Fact]
    public async Task MoreShelvesPopup_FiltersAllCustomShelves_AndExcludesAllBooks()
    {
        await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        await _host.Library.CreateShelfAsync("夜读");
        await _host.Library.CreateShelfAsync("旧梦");
        await shelf.RefreshAsync();

        Assert.Equal(2, shelf.MoreShelfTotalCount);
        Assert.Equal(["夜读", "旧梦"], shelf.MoreShelfTabs.Select(t => t.Name));
        Assert.Equal("全部书架（2）", shelf.MoreShelvesTitle);
        Assert.False(shelf.IsAnyPopupOpen);

        shelf.ToggleMoreShelvesCommand.Execute(null);
        Assert.True(shelf.IsMoreShelvesOpen);
        Assert.True(shelf.IsAnyPopupOpen);
        Assert.Equal(string.Empty, shelf.MoreShelfFilter);

        shelf.MoreShelfFilter = " 夜 ";
        Assert.Equal(["夜读"], shelf.MoreShelfTabs.Select(t => t.Name));
        Assert.Equal("全部书架 · 命中 1 / 2", shelf.MoreShelvesTitle);

        // 与其他浮层互斥
        shelf.ToggleSortPopupCommand.Execute(null);
        Assert.False(shelf.IsMoreShelvesOpen);
        Assert.True(shelf.IsSortPopupOpen);
        Assert.True(shelf.IsAnyPopupOpen);
    }

    [Fact]
    public async Task BatchDeleteShelves_RequiresConfirm_AndKeepsBooks()
    {
        await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();

        var night = await _host.Library.CreateShelfAsync("夜读");
        var old = await _host.Library.CreateShelfAsync("旧梦");
        var third = await _host.Library.CreateShelfAsync("待看");
        await shelf.RefreshAsync();
        await shelf.SelectShelfAsync(night.Id);
        int bookCount = (await _host.Library.GetShelfAsync()).Count;

        shelf.ToggleMoreShelvesBatchModeCommand.Execute(null);
        Assert.True(shelf.IsMoreShelvesBatchMode);
        Assert.Equal(0, shelf.BatchSelectedCount);

        var tabs = shelf.ShelfTabs.Where(t => t.Id is not null).ToList();
        shelf.ToggleBatchSelectionCommand.Execute(tabs.Single(t => t.Id == night.Id));
        shelf.ToggleBatchSelectionCommand.Execute(tabs.Single(t => t.Id == old.Id));
        Assert.Equal(2, shelf.BatchSelectedCount);
        Assert.Equal("删除所选（2）", shelf.BatchDeleteText);

        shelf.DeleteSelectedShelvesCommand.Execute(null);
        Assert.False(shelf.IsMoreShelvesOpen);
        Assert.False(shelf.IsAnyPopupOpen);
        var confirm = Assert.Single(_host.Confirms);
        Assert.Equal("删除选中的 2 个书架？", confirm.Title);
        Assert.Equal("删除书架", confirm.OkText);

        _host.AcceptLastConfirm();
        await shelf.PendingBatchDeletion!;

        Assert.Equal([third.Id], (await _host.Library.ListShelvesAsync()).Select(s => s.Id));
        Assert.Null(shelf.CurrentShelfId);
        Assert.Equal(bookCount, (await _host.Library.GetShelfAsync()).Count);
        Assert.False(shelf.IsMoreShelvesBatchMode);
        Assert.Contains("已删除 2 个书架", _host.Toasts);
    }

    [Fact]
    public async Task BookBatch_CopyToMultipleTargets_IsIdempotent_AndAutoExits()
    {
        var (idA, idB, _) = await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();
        var night = await _host.Library.CreateShelfAsync("夜读");
        var old = await _host.Library.CreateShelfAsync("旧梦");
        await _host.Library.AddBookToShelfAsync(night.Id, idA); // 已存在，应幂等跳过
        await shelf.RefreshAsync();

        Assert.False(shelf.CanRemoveSelectedBooks); // 「全部书籍」下禁用移出
        var bookAVm = shelf.Books.Single(b => b.Book.Id == idA);
        var bookBVm = shelf.Books.Single(b => b.Book.Id == idB);
        shelf.EnterBookBatchModeCommand.Execute(bookAVm);
        Assert.True(shelf.IsBookBatchMode);
        Assert.Equal(1, shelf.BookBatchSelectedCount);
        shelf.ToggleBookBatchSelectionCommand.Execute(bookBVm);
        Assert.Equal(2, shelf.BookBatchSelectedCount);
        Assert.Equal("已选 2 本", shelf.BookBatchCountText);

        shelf.OpenCopyTargetsCommand.Execute(null);
        Assert.True(shelf.IsCopyTargetOpen);
        Assert.Equal(["夜读", "旧梦"], shelf.CopyTargetTabs.Select(t => t.Name));
        shelf.ToggleCopyTargetCommand.Execute(shelf.CopyTargetTabs[0]);
        shelf.ToggleCopyTargetCommand.Execute(shelf.CopyTargetTabs[1]);
        Assert.Equal("复制（2 本）", shelf.CopyTargetConfirmText);

        _host.ClearToasts();
        shelf.ConfirmCopyBooksCommand.Execute(null);
        await shelf.PendingBookBatchCopy!;

        Assert.False(shelf.IsBookBatchMode);
        Assert.False(shelf.IsCopyTargetOpen);
        Assert.Equal(0, shelf.BookBatchSelectedCount);
        Assert.Contains("跳过 1 项已存在", _host.Toasts[^1]);
        Assert.Equal(2, (await _host.Library.GetShelfIdsForBookAsync(idA)).Count);
        Assert.Contains(old.Id, await _host.Library.GetShelfIdsForBookAsync(idB));
        Assert.Equal(3, (await _host.Library.GetShelfAsync()).Count);
    }

    [Fact]
    public async Task BookBatch_RemoveFromCurrentShelf_AndDeleteBooks_WithConfirm()
    {
        var (idA, idB, _) = await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();
        var night = await _host.Library.CreateShelfAsync("夜读");
        await _host.Library.AddBookToShelfAsync(night.Id, idA);
        await _host.Library.AddBookToShelfAsync(night.Id, idB);
        await shelf.RefreshAsync();
        await shelf.SelectShelfAsync(night.Id);
        Assert.Equal(2, shelf.Books.Count);

        shelf.EnterBookBatchModeCommand.Execute(shelf.Books[0]);
        shelf.ToggleSelectAllVisibleBooksCommand.Execute(null);
        Assert.Equal(2, shelf.BookBatchSelectedCount);
        Assert.Equal("取消全选", shelf.BookBatchSelectAllText);
        Assert.Equal("移出「夜读」", shelf.BookBatchRemoveText);

        shelf.RemoveSelectedBooksCommand.Execute(null);
        await shelf.PendingBookBatchRemoval!;
        Assert.False(shelf.IsBookBatchMode);
        Assert.Empty(shelf.Books);
        Assert.Equal(3, (await _host.Library.GetShelfAsync()).Count); // 书仍在书库

        await shelf.SelectShelfAsync(null);
        shelf.EnterBookBatchModeCommand.Execute(shelf.Books[0]);
        shelf.ToggleBookBatchSelectionCommand.Execute(shelf.Books[1]);
        int confirmsBefore = _host.Confirms.Count;
        shelf.DeleteSelectedBooksCommand.Execute(null);
        Assert.Equal(confirmsBefore + 1, _host.Confirms.Count);
        var confirm = _host.Confirms[^1];
        Assert.Equal("从书库删除选中的 2 本书？", confirm.Title);
        confirm.OnCancel?.Invoke();
        Assert.True(shelf.IsBookBatchMode); // 取消确认保留多选态与勾选

        shelf.DeleteSelectedBooksCommand.Execute(null);
        _host.AcceptLastConfirm();
        await shelf.PendingBookBatchDeletion!;
        Assert.False(shelf.IsBookBatchMode);
        Assert.Single(shelf.Books);
        Assert.Contains("已从书库删除 2 本书", _host.Toasts);
    }

    [Fact]
    public async Task DragDrop_SingleBookAndBatchSelection_KeepSemantics()
    {
        var (idA, idB, _) = await SeedThreeAsync();
        var shelf = CreateShelf();
        await shelf.RefreshAsync();
        var target = await _host.Library.CreateShelfAsync("拖放目标");

        // 非多选态拖动：只加入被拖那一本，幂等重复拖放给出跳过反馈
        shelf.DropSingleBookCommand.Execute((idA, target.Id));
        await shelf.PendingSingleBookDrop!;
        Assert.Contains(target.Id, await _host.Library.GetShelfIdsForBookAsync(idA));
        Assert.DoesNotContain(target.Id, await _host.Library.GetShelfIdsForBookAsync(idB));
        Assert.Contains("已将《甲书》加入「拖放目标」", _host.Toasts[^1]);

        shelf.DropSingleBookCommand.Execute((idA, target.Id));
        await shelf.PendingSingleBookDrop!;
        Assert.Contains("已存在，跳过", _host.Toasts[^1]);

        // 多选态拖动：全部已勾选书籍一起加入目标书架，完成后自动退出并清空勾选
        shelf.EnterBookBatchModeCommand.Execute(shelf.Books.First(b => b.Book.Id == idA));
        shelf.ToggleBookBatchSelectionCommand.Execute(shelf.Books.First(b => b.Book.Id == idB));
        Assert.Equal(2, shelf.BookBatchSelectedCount);

        shelf.DropSelectedBooksCommand.Execute(target.Id);
        await shelf.PendingSingleBookDrop!;
        Assert.Contains(target.Id, await _host.Library.GetShelfIdsForBookAsync(idA));
        Assert.Contains(target.Id, await _host.Library.GetShelfIdsForBookAsync(idB));
        Assert.False(shelf.IsBookBatchMode);
        Assert.Equal(0, shelf.BookBatchSelectedCount);
        Assert.Contains("已将 2 本书加入「拖放目标」（跳过 1 项已存在）", _host.Toasts[^1]);

        shelf.HintCollapsedShelfDropCommand.Execute(null);
        Assert.Equal("折叠的书架请在「复制到书架」中选择", _host.Toasts[^1]);
    }
}

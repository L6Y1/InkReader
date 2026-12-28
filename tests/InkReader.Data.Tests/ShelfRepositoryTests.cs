using InkReader.Data.Models;
using InkReader.Data.Repositories;
using InkReader.Data.Services;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Tests;

/// <summary>多书架与归属：名称校验、幂等归属、删除范围与旧库升级。</summary>
public sealed class ShelfRepositoryTests
{
    [Fact]
    public async Task ValidateName_RejectsEmptyTooLongBuiltinAndDuplicateIgnoringLatinCase()
    {
        using var ws = new TempWorkspace();
        await using var lib = LibraryService.OpenAt(ws.DbPath);

        Assert.Equal("请输入书架名称", await lib.ValidateShelfNameAsync("   "));
        Assert.Equal("书架名称不能超过 20 个字", await lib.ValidateShelfNameAsync(new string('字', 21)));
        Assert.Equal("「全部书籍」是内置名称，请换一个名称", await lib.ValidateShelfNameAsync(" 全部书籍 "));
        Assert.Null(await lib.ValidateShelfNameAsync(new string('字', 20)));

        var shelf = await lib.CreateShelfAsync("  Night ");
        Assert.Equal("Night", shelf.Name);
        Assert.Equal("已有同名书架，请换一个名称", await lib.ValidateShelfNameAsync("nIgHt"));
        Assert.Null(await lib.ValidateShelfNameAsync("night", shelf.Id));
        var other = await lib.CreateShelfAsync("Other");
        Assert.Equal("已有同名书架，请换一个名称", await lib.ValidateShelfNameAsync("other", shelf.Id));
        Assert.Null(await lib.ValidateShelfNameAsync(other.Name, other.Id));
    }

    [Fact]
    public async Task CreateAndRename_PersistAcrossReopen_InCreationOrder()
    {
        using var ws = new TempWorkspace();
        await using (var lib = LibraryService.OpenAt(ws.DbPath))
        {
            var a = await lib.CreateShelfAsync("夜读");
            var b = await lib.CreateShelfAsync("旧梦");
            var renamed = await lib.RenameShelfAsync(a.Id, "远行");
            Assert.NotNull(renamed);
            Assert.Equal("远行", renamed.Name);
        }

        await using var reopened = LibraryService.OpenAt(ws.DbPath);
        var shelves = await reopened.ListShelvesAsync();
        Assert.Equal(["远行", "旧梦"], shelves.Select(s => s.Name));
    }

    [Fact]
    public async Task Membership_AllowsMultipleShelves_IsIdempotent_AndJoinTimeIsPerShelf()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("长夜.txt", chapters: 3);
        await using var lib = LibraryService.OpenAt(ws.DbPath);
        var (_, bookId, _) = await lib.OpenBookAsync(path);

        var a = await lib.CreateShelfAsync("夜读");
        var b = await lib.CreateShelfAsync("远行");
        Assert.True(await lib.AddBookToShelfAsync(a.Id, bookId));
        Assert.False(await lib.AddBookToShelfAsync(a.Id, bookId));
        await Task.Delay(5);
        Assert.True(await lib.AddBookToShelfAsync(b.Id, bookId));

        Assert.Equal([a.Id, b.Id], await lib.GetShelfIdsForBookAsync(bookId));
        Assert.Equal(1, await lib.CountBooksInShelfAsync(a.Id));
        var entriesA = await lib.GetShelfEntriesAsync(a.Id);
        var entriesB = await lib.GetShelfEntriesAsync(b.Id);
        Assert.Single(entriesA);
        Assert.Single(entriesB);
        Assert.True(entriesB[0].JoinedAt >= entriesA[0].JoinedAt);

        var all = await lib.GetShelfEntriesAsync(null);
        Assert.Single(all);
        Assert.True(entriesA[0].JoinedAt >= all[0].JoinedAt);
    }

    [Fact]
    public async Task RemoveFromShelf_AndDeleteShelf_KeepBookAndReadingData()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("甲.txt", chapters: 4);
        await using var lib = LibraryService.OpenAt(ws.DbPath);
        var (_, bookId, _) = await lib.OpenBookAsync(path);
        await lib.SaveProgressAsync(bookId, new ProgressSnapshot(1, 10, 42, DateTimeOffset.UtcNow));
        await lib.AddBookmarkAsync(bookId, 1, 20, "摘录", null);

        var a = await lib.CreateShelfAsync("夜读");
        var b = await lib.CreateShelfAsync("远行");
        await lib.AddBookToShelfAsync(a.Id, bookId);
        await lib.AddBookToShelfAsync(b.Id, bookId);

        Assert.True(await lib.RemoveBookFromShelfAsync(a.Id, bookId));
        Assert.Equal([b.Id], await lib.GetShelfIdsForBookAsync(bookId));
        Assert.Equal(42, (await lib.LoadProgressAsync(bookId))!.Percent, 6);
        Assert.Single(await lib.GetBookmarksAsync(bookId));

        await lib.DeleteShelfAsync(b.Id);
        Assert.Empty(await lib.GetShelfIdsForBookAsync(bookId));
        Assert.Single(await lib.GetShelfAsync());
        Assert.Equal(42, (await lib.LoadProgressAsync(bookId))!.Percent, 6);
        Assert.Single(await lib.GetBookmarksAsync(bookId));
    }

    [Fact]
    public async Task DeleteBook_CascadesMembershipProgressBookmarksAndCache_LeavesSourceFile()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("甲.txt", chapters: 4);
        await using var lib = LibraryService.OpenAt(ws.DbPath);
        var (_, bookId, _) = await lib.OpenBookAsync(path);
        await lib.SaveProgressAsync(bookId, new ProgressSnapshot(1, 10, 42, DateTimeOffset.UtcNow));
        await lib.AddBookmarkAsync(bookId, 1, 20, "摘录", null);
        var shelf = await lib.CreateShelfAsync("夜读");
        await lib.AddBookToShelfAsync(shelf.Id, bookId);

        await lib.RemoveFromShelfAsync(bookId);

        Assert.Empty(await lib.GetShelfAsync());
        Assert.Single(await lib.ListShelvesAsync());
        Assert.Equal(0, await lib.CountBooksInShelfAsync(shelf.Id));
        Assert.Null(await lib.LoadProgressAsync(bookId));
        Assert.Empty(await lib.GetBookmarksAsync(bookId));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Upgrade_OldDatabaseWithoutShelfTables_KeepsBooksAndReadingData()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("旧书.txt", chapters: 3);
        await using (var lib = LibraryService.OpenAt(ws.DbPath))
        {
            var (_, bookId, _) = await lib.OpenBookAsync(path);
            await lib.SaveProgressAsync(bookId, new ProgressSnapshot(1, 12, 33, DateTimeOffset.UtcNow));
            await lib.AddBookmarkAsync(bookId, 1, 24, "书签", null);
        }

        // 模拟旧库：移除新表后重新打开，InitSchema 必须幂等补齐
        await using (var conn = new SqliteConnection($"Data Source={ws.DbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DROP TABLE shelf_book; DROP TABLE shelf;";
            cmd.ExecuteNonQuery();
        }

        await using var upgraded = LibraryService.OpenAt(ws.DbPath);
        Assert.Empty(await upgraded.ListShelvesAsync());
        var books = await upgraded.GetShelfAsync();
        var book = Assert.Single(books);
        Assert.Equal("旧书.txt", book.Title);
        Assert.Equal(33, book.Progress!.Percent, 6);
        Assert.Single(await upgraded.GetBookmarksAsync(book.Id));
    }
}

using InkReader.Data.Models;
using InkReader.Data.Repositories;

namespace InkReader.Data.Tests;

public class BookRepositoryTests
{
    [Fact]
    public async Task Upsert_Twice_ReturnsSameId_AndUpdatesMetadata()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);

        long id1 = await books.UpsertAsync("/books/a.txt", "小说A", 1024, 500, "utf-8");
        long id2 = await books.UpsertAsync("/books/a.txt", "小说A（修订）", 2048, 900, "gb18030");

        Assert.Equal(id1, id2);
        var book = await books.FindByIdAsync(id1);
        Assert.NotNull(book);
        Assert.Equal("小说A（修订）", book.Title);
        Assert.Equal(2048, book.FileSize);
        Assert.Equal("gb18030", book.EncodingName);
    }

    [Fact]
    public async Task List_OrdersByLastReadDesc()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);

        long a = await books.UpsertAsync("/books/a.txt", "A", 1, 1, null);
        long b = await books.UpsertAsync("/books/b.txt", "B", 1, 1, null);
        long c = await books.UpsertAsync("/books/c.txt", "C", 1, 1, null);

        await books.TouchLastReadAsync(b);
        await Task.Delay(5); // 保证时间戳有序
        await books.TouchLastReadAsync(a);

        var list = await books.ListAsync();
        Assert.Equal(new[] { a, b, c }, list.Select(x => x.Id).ToArray());
    }

    [Fact]
    public async Task Remove_CascadesProgressAndCache()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var progress = new ProgressRepository(db);

        long id = await books.UpsertAsync("/books/a.txt", "A", 1, 1, null);
        await progress.SaveAsync(id, new ProgressSnapshot(3, 120, 4.5, DateTimeOffset.UtcNow));
        await books.RemoveAsync(id);

        Assert.Empty(await books.ListAsync());
        Assert.Null(await progress.LoadAsync(id));
    }

    [Fact]
    public async Task FindByPath_ReturnsNullForUnknown()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        Assert.Null(await books.FindByPathAsync("/nope.txt"));
    }
}

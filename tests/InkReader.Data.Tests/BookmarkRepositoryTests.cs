using InkReader.Data.Repositories;

namespace InkReader.Data.Tests;

public class BookmarkRepositoryTests
{
    [Fact]
    public async Task AddListRemove_RoundTrip_AndOrderedByOffset()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var bm = new BookmarkRepository(db);

        long bookId = await books.UpsertAsync("/books/a.txt", "A", 1, 1, null);
        long id2 = await bm.AddAsync(bookId, chapterIndex: 5, charOffset: 2000, "摘录二", null);
        long id1 = await bm.AddAsync(bookId, chapterIndex: 2, charOffset: 400, "摘录一", "笔记");

        var list = await bm.ListAsync(bookId);
        Assert.Equal(new[] { id1, id2 }, list.Select(x => x.Id).ToArray()); // 按偏移排序
        Assert.Equal(2, list[0].ChapterIndex);
        Assert.Equal("摘录一", list[0].Excerpt);
        Assert.Equal("笔记", list[0].Note);

        await bm.RemoveAsync(id1);
        var after = await bm.ListAsync(bookId);
        Assert.Single(after);
        Assert.Equal(id2, after[0].Id);
    }

    [Fact]
    public async Task BookRemoved_CascadesBookmarks()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var bm = new BookmarkRepository(db);

        long bookId = await books.UpsertAsync("/books/a.txt", "A", 1, 1, null);
        await bm.AddAsync(bookId, 0, 0, null, null);
        await books.RemoveAsync(bookId);

        Assert.Empty(await bm.ListAsync(bookId));
    }

    [Fact]
    public async Task List_OtherBookNotIncluded()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var bm = new BookmarkRepository(db);

        long a = await books.UpsertAsync("/a.txt", "A", 1, 1, null);
        long b = await books.UpsertAsync("/b.txt", "B", 1, 1, null);
        await bm.AddAsync(a, 0, 10, null, null);
        await bm.AddAsync(b, 0, 20, null, null);

        Assert.Single(await bm.ListAsync(a));
    }
}

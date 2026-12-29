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

        // 时间戳直接写死：原来靠 Upsert/Touch + Task.Delay(5) 依赖墙钟，
        // 三个测试项目并行跑时同一毫秒会被合并，排序退化成不稳定顺序（曾偶发 [a,c,b]）。
        // 基准取当前毫秒 —— Upsert 会把 last_read_at 写成「现在」，写死 1970 的常量会被它压过。
        long baseMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await SetLastReadAsync(db, c, baseMs + 1_000);
        await SetLastReadAsync(db, b, baseMs + 2_000);
        await SetLastReadAsync(db, a, baseMs + 3_000);

        var list = await books.ListAsync();
        Assert.Equal(new[] { a, b, c }, list.Select(x => x.Id).ToArray());
    }

    private static async Task SetLastReadAsync(AppDatabase db, long bookId, long unixMs)
    {
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE book SET last_read_at = $t WHERE id = $id;";
        cmd.Parameters.AddWithValue("$t", unixMs);
        cmd.Parameters.AddWithValue("$id", bookId);
        await cmd.ExecuteNonQueryAsync();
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

    [Fact]
    public async Task Upsert_WithoutTouchingLastRead_LeavesLastReadNull()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);

        long id = await books.UpsertAsync("/books/new.txt", "新书", 128, 64, "utf-8", touchLastRead: false);
        var book = await books.FindByIdAsync(id);
        Assert.NotNull(book);
        Assert.Null(book.LastReadAt);
    }
}

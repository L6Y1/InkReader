using InkReader.Data.Services;
using InkReader.Data.Models;

namespace InkReader.Data.Tests;

/// <summary>
/// M3 核心验收：断点续读闭环 + 章节索引缓存。
/// 由于 LibraryService 在 App 程序集（WPF），此处通过反射-free 的直接引用测试；
/// 若测试项目无法引用 WPF 程序集，则本文件不编译（当前 sln 中 App.Tests 已验证可行）。
/// </summary>
public class LibraryServiceTests
{
    [Fact]
    public async Task ResumeLoop_OpenSaveReopen_RestoresProgress_AndCacheHits()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("闭环.txt", chapters: 40);
        await using var lib = LibraryService.OpenAt(ws.DbPath);

        // 第一次打开：建立索引
        var (ctx1, bookId, fromCache1) = await lib.OpenBookAsync(path);
        Assert.False(fromCache1);
        Assert.Equal(40, ctx1.Index.Chapters.Count);

        // 模拟读到第 17 章中间
        var ch = ctx1.Index.Chapters[16];
        await lib.SaveProgressAsync(bookId, new ProgressSnapshot(
            ChapterIndex: 16, ChapterCharOffset: 50, Percent: 42.5, DateTimeOffset.UtcNow));

        // 第二次打开：缓存命中，进度完整恢复
        var (ctx2, bookId2, fromCache2) = await lib.OpenBookAsync(path);
        Assert.True(fromCache2);
        Assert.Equal(bookId, bookId2);
        Assert.Equal(40, ctx2.Index.Chapters.Count);

        var saved = await lib.LoadProgressAsync(bookId2);
        Assert.NotNull(saved);
        Assert.Equal(16, saved.ChapterIndex);
        Assert.Equal(50, saved.ChapterCharOffset);
        Assert.Equal(42.5, saved.Percent, precision: 6);

        // 恢复后的章节文本与原文一致
        string text = await ctx2.LoadChapterTextAsync(saved.ChapterIndex);
        Assert.Equal(await ctx1.LoadChapterTextAsync(16), text);

        // 书架列表中该书带进度
        var shelf = await lib.GetShelfAsync();
        var book = Assert.Single(shelf);
        Assert.NotNull(book.Progress);
        Assert.Equal(16, book.Progress.ChapterIndex);
    }

    [Fact]
    public async Task FileModified_CacheInvalidates_Reindexes()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("变更.txt", chapters: 5);
        await using var lib = LibraryService.OpenAt(ws.DbPath);

        var (_, id1, fromCache1) = await lib.OpenBookAsync(path);
        Assert.False(fromCache1);

        var (_, id2, fromCache2) = await lib.OpenBookAsync(path);
        Assert.True(fromCache2);
        Assert.Equal(id1, id2);

        ws.TouchFile(path, "第6章 追加\r\n追加内容\r\n");
        var (ctx3, id3, fromCache3) = await lib.OpenBookAsync(path);
        Assert.False(fromCache3);   // 文件变了 → 缓存失效重新索引
        Assert.Equal(6, ctx3.Index.Chapters.Count);
        Assert.Equal(id1, id3);
    }

    [Fact]
    public async Task ImportBookAsync_CachesNewBookWithoutLastRead_AndSkipsExisting()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("静默导入.txt", chapters: 4);
        await using var lib = LibraryService.OpenAt(ws.DbPath);

        var first = await lib.ImportBookAsync(path);
        Assert.True(first.IsNew);

        var imported = Assert.Single(await lib.GetShelfAsync());
        Assert.Equal(first.BookId, imported.Id);
        Assert.Null(imported.LastReadAt);
        Assert.Null(imported.Progress);
        Assert.True(imported.TotalChars > 0);

        // 已有进度与阅读时间在重复导入时保持不变
        var readAt = DateTimeOffset.UtcNow;
        await lib.SaveProgressAsync(first.BookId, new ProgressSnapshot(1, 20, 25, readAt));
        var before = (await lib.GetShelfAsync()).Single(b => b.Id == first.BookId);

        var second = await lib.ImportBookAsync(path);
        Assert.False(second.IsNew);
        Assert.Equal(first.BookId, second.BookId);

        var after = (await lib.GetShelfAsync()).Single(b => b.Id == first.BookId);
        Assert.Equal(before.LastReadAt, after.LastReadAt);
        Assert.Equal(25, after.Progress!.Percent, precision: 6);

        // 首次打开时命中导入阶段写入的章节缓存
        var (ctx, openId, fromCache) = await lib.OpenBookAsync(path);
        Assert.True(fromCache);
        Assert.Equal(first.BookId, openId);
        Assert.Equal(4, ctx.Index.Chapters.Count);
    }

    [Fact]
    public async Task FindShelfByNameAsync_MatchesCaseInsensitively()
    {
        using var ws = new TempWorkspace();
        await using var lib = LibraryService.OpenAt(ws.DbPath);

        var created = await lib.CreateShelfAsync("SciFi");
        var found = await lib.FindShelfByNameAsync("  scifi  ");
        Assert.NotNull(found);
        Assert.Equal(created.Id, found.Id);
        Assert.Null(await lib.FindShelfByNameAsync("   "));
        Assert.Null(await lib.FindShelfByNameAsync("不存在"));
    }

    [Fact]
    public async Task ConcurrentOperations_SettingsProgressBookmarksAndShelves_DoNotCorruptOrThrow()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("并发测试.txt", chapters: 5);
        await using var lib = LibraryService.OpenAt(ws.DbPath);

        var imported = await lib.ImportBookAsync(path);
        long bookId = imported.BookId;
        var shelfIds = new long[5];
        for (int i = 0; i < shelfIds.Length; i++)
            shelfIds[i] = (await lib.CreateShelfAsync($"并发书架{i}")).Id;

        var tasks = new List<Task>();
        for (int i = 0; i < 12; i++)
        {
            int idx = i;
            tasks.Add(Task.Run(async () =>
            {
                await lib.SaveSettingAsync($"k.{idx}", $"v-{idx}");
                _ = await lib.GetSettingAsync<string>($"k.{idx}");
            }));
            tasks.Add(Task.Run(async () =>
            {
                await lib.SaveProgressAsync(bookId, new ProgressSnapshot(idx % 5, idx * 10, idx * 2.5, DateTimeOffset.UtcNow));
                _ = await lib.LoadProgressAsync(bookId);
            }));
            tasks.Add(Task.Run(async () =>
            {
                await lib.AddBookmarkAsync(bookId, idx % 5, idx * 3, $"摘录{idx}", null);
                _ = await lib.GetBookmarksAsync(bookId);
            }));
            tasks.Add(Task.Run(async () =>
            {
                long sid = shelfIds[idx % shelfIds.Length];
                await lib.AddBookToShelfAsync(sid, bookId);
                _ = await lib.GetShelfEntriesAsync(sid);
            }));
        }

        await Task.WhenAll(tasks);

        for (int i = 0; i < 12; i++)
            Assert.Equal($"v-{i}", await lib.GetSettingAsync<string>($"k.{i}"));
        Assert.NotNull(await lib.LoadProgressAsync(bookId));
        Assert.Equal(12, (await lib.GetBookmarksAsync(bookId)).Count);
        foreach (long sid in shelfIds)
        {
            var entries = await lib.GetShelfEntriesAsync(sid);
            var entry = Assert.Single(entries);
            Assert.Equal(bookId, entry.Book.Id);
        }
    }
}

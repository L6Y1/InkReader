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
}

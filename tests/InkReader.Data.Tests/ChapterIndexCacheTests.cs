using InkReader.Core.EncodingDetection;
using InkReader.Core.IO;
using InkReader.Data.Cache;
using InkReader.Data.Repositories;

namespace InkReader.Data.Tests;

public class ChapterIndexCacheTests
{
    [Fact]
    public async Task Cache_Hit_RestoresIndex_AndChapterTextMatches()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("hit.txt", chapters: 25);
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);

        long bookId = await books.UpsertAsync(path, "命中测试", new FileInfo(path).Length, 0, null);

        // 第一次：正常索引并写缓存
        var det = EncodingDetector.Detect(path);
        var ctx = BookLoader.Open(path, det);
        long totalChars = ctx.Index.TotalChars;
        await books.UpsertAsync(path, "命中测试", new FileInfo(path).Length, totalChars, det.Encoding.WebName);
        await cache.SaveAsync(bookId, path, det, ctx.Index);

        // 第二次：命中缓存，跳过索引，内容必须逐章一致
        var cached = await cache.TryGetAsync(bookId, path);
        Assert.NotNull(cached);
        Assert.Equal(det.Encoding.WebName, cached.Value.Detection.Encoding.WebName);
        Assert.Equal(det.BomLength, cached.Value.Detection.BomLength);
        Assert.Equal("缓存", cached.Value.Detection.Method);

        var viaCache = BookLoader.OpenWithIndex(path, cached.Value.Detection, cached.Value.Index);
        Assert.Equal(ctx.Index.Chapters.Count, viaCache.Index.Chapters.Count);
        for (int i = 0; i < ctx.Index.Chapters.Count; i += 5)
        {
            string a = await ctx.LoadChapterTextAsync(i);
            string b = await viaCache.LoadChapterTextAsync(i);
            Assert.Equal(a, b);
        }
    }

    [Fact]
    public async Task Cache_Miss_WhenFileModified()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("miss.txt", chapters: 5);
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);

        long bookId = await books.UpsertAsync(path, "失效测试", new FileInfo(path).Length, 0, null);
        var det = EncodingDetector.Detect(path);
        var ctx = BookLoader.Open(path, det);
        await cache.SaveAsync(bookId, path, det, ctx.Index);

        // 文件变更（追加内容 + mtime 变化）→ 缓存失效
        ws.TouchFile(path, "第6章 新增章节\r\n新增内容。\r\n");
        Assert.Null(await cache.TryGetAsync(bookId, path));
    }

    [Fact]
    public async Task Cache_Miss_WhenNeverSaved()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("never.txt", chapters: 3);
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);

        long bookId = await books.UpsertAsync(path, "无缓存", 1, 0, null);
        Assert.Null(await cache.TryGetAsync(bookId, path));
    }

    [Fact]
    public async Task Serializer_RoundTrip_PreservesVirtualChapters()
    {
        using var ws = new TempWorkspace();
        // 无标题长文本 → 虚拟分章
        string path = Path.Combine(ws.Dir, "virtual.txt");
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("这是一段没有章节标题的正文，用于虚拟分章序列化测试。", 5000)));
        await using var db = new AppDatabase(ws.DbPath);

        var det = EncodingDetector.Detect(path);
        var ctx = BookLoader.Open(path, det);
        Assert.True(ctx.Index.IsVirtual);

        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);
        long bookId = await books.UpsertAsync(path, "虚拟", 1, 0, null);
        await cache.SaveAsync(bookId, path, det, ctx.Index);

        var cached = await cache.TryGetAsync(bookId, path);
        Assert.NotNull(cached);
        var restored = BookLoader.OpenWithIndex(path, cached.Value.Detection, cached.Value.Index);
        Assert.True(restored.Index.IsVirtual);
        Assert.Equal(ctx.Index.Chapters.Count, restored.Index.Chapters.Count);
        Assert.Equal(ctx.Index.TotalChars, restored.Index.TotalChars);
        Assert.Equal(ctx.Index.Chapters[^1].Title, restored.Index.Chapters[^1].Title);
    }
}

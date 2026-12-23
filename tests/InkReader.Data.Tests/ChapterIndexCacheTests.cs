using InkReader.Core.EncodingDetection;
using InkReader.Core.IO;
using InkReader.Data.Cache;
using InkReader.Core.Toc;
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
    public async Task OldCacheFormat_WithoutVersion_IsMiss_AndGetsRebuilt()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("oldcache.txt", chapters: 5);
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);

        long bookId = await books.UpsertAsync(path, "旧缓存", new FileInfo(path).Length, 0, null);
        // 模拟升级前写入的缓存：没有 Version / Groups 字段
        await using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO chapter_index_cache (book_id, file_stamp, encoding_name, bom_length, chapters_json)
                VALUES ($book, $stamp, 'utf-8', 0, $json);
                """;
            cmd.Parameters.AddWithValue("$book", bookId);
            cmd.Parameters.AddWithValue("$stamp", FileStamp.Compute(path));
            cmd.Parameters.AddWithValue("$json",
                "{\"TotalChars\":100,\"FileLength\":100,\"IsVirtual\":false,\"Chapters\":[]}");
            await cmd.ExecuteNonQueryAsync();
        }

        Assert.Null(await cache.TryGetAsync(bookId, path));

        // 重新索引并写回新格式后可以命中
        var det = EncodingDetector.Detect(path);
        var ctx = BookLoader.Open(path, det);
        await cache.SaveAsync(bookId, path, det, ctx.Index);
        var cached = await cache.TryGetAsync(bookId, path);
        Assert.NotNull(cached);
        Assert.Equal(ctx.Index.Chapters.Count, cached.Value.Index.Chapters.Count);
    }

    [Fact]
    public async Task PreviousVersionCache_IsMiss_AndGetsRebuilt()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("v2cache.txt", chapters: 5);
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);

        long bookId = await books.UpsertAsync(path, "旧版缓存", new FileInfo(path).Length, 0, null);
        // 模拟上一版（Version = 6）写入的缓存：结构相同但缺少装饰标题 / 内嵌重复标题 / 外来插入章节清理，必须按未命中重建
        await using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO chapter_index_cache (book_id, file_stamp, encoding_name, bom_length, chapters_json)
                VALUES ($book, $stamp, 'utf-8', 0, $json);
                """;
            cmd.Parameters.AddWithValue("$book", bookId);
            cmd.Parameters.AddWithValue("$stamp", FileStamp.Compute(path));
            cmd.Parameters.AddWithValue("$json",
                "{\"Version\":6,\"TotalChars\":100,\"FileLength\":100,\"IsVirtual\":false,\"Chapters\":[],\"Groups\":[]}");
            await cmd.ExecuteNonQueryAsync();
        }

        Assert.Null(await cache.TryGetAsync(bookId, path));
    }

    [Fact]
    public async Task Serializer_RoundTrip_PreservesGroupsAndUnitNumber()
    {
        string text =
            "第一卷 雾起\n\n第一章 甲\n正文一。\n\n" +
            "第一百零二章 乙\n正文二。\n";
        using var ws = new TempWorkspace();
        string path = Path.Combine(ws.Dir, "volumes.txt");
        File.WriteAllText(path, text);

        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);
        long bookId = await books.UpsertAsync(path, "分卷", 1, 0, null);

        var det = EncodingDetector.Detect(path);
        var ctx = BookLoader.Open(path, det);
        Assert.Single(ctx.Index.Groups);
        await cache.SaveAsync(bookId, path, det, ctx.Index);

        var cached = await cache.TryGetAsync(bookId, path);
        Assert.NotNull(cached);
        var restored = cached.Value.Index;
        Assert.Single(restored.Groups);
        Assert.Equal("第一卷 雾起", restored.Groups[0].Title);
        Assert.Equal(2, restored.Groups[0].ChapterCount);
        Assert.Equal(0, restored.Chapters[0].GroupIndex);
        Assert.Equal(1, restored.Chapters[0].Number);
        Assert.Equal(102, restored.Chapters[1].Number);
        Assert.Equal("第一卷 雾起 · 第一章 甲", restored.QualifiedTitle(0));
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

    [Fact]
    public async Task Cache_Checks_RulesFingerprint_And_RoundTrips_RuleHits()
    {
        using var ws = new TempWorkspace();
        string path = ws.CreateBook("rules.txt", chapters: 6);
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var cache = new ChapterIndexCache(db);

        long bookId = await books.UpsertAsync(path, "规则指纹", new FileInfo(path).Length, 0, null);
        var det = EncodingDetector.Detect(path);
        var ctx = BookLoader.Open(path, det);
        await cache.SaveAsync(bookId, path, det, ctx.Index);

        string defaultFp = TocRuleEngine.Default.Fingerprint;
        Assert.False(string.IsNullOrEmpty(defaultFp));
        Assert.Equal(defaultFp, ctx.Index.RulesFingerprint);
        Assert.True(ctx.Index.RuleHits.Count > 0);

        // 指纹一致：命中，且逐规则命中数往返一致
        var hit = await cache.TryGetAsync(bookId, path, defaultFp);
        Assert.NotNull(hit);
        Assert.Equal(defaultFp, hit.Value.Index.RulesFingerprint);
        Assert.Equal(ctx.Index.RuleHits, hit.Value.Index.RuleHits);

        // 指纹不一致（目录规则变化）→ 未命中
        Assert.Null(await cache.TryGetAsync(bookId, path, "另一个规则指纹"));
        // 不校验指纹的调用（测试辅助）仍可读取
        Assert.NotNull(await cache.TryGetAsync(bookId, path));
    }

    [Fact]
    public async Task BookmarkRepository_UpdatePosition_KeepsExcerptAndMovesOffset()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var bookmarks = new BookmarkRepository(db);
        long bookId = await books.UpsertAsync(ws.CreateBook("bm.txt", chapters: 2), "书签", 1, 0, null);
        long id = await bookmarks.AddAsync(bookId, 1, 120, "摘录", "备注");

        await bookmarks.UpdatePositionAsync(id, 3, 40);

        var moved = Assert.Single(await bookmarks.ListAsync(bookId));
        Assert.Equal(3, moved.ChapterIndex);
        Assert.Equal(40, moved.CharOffset);
        Assert.Equal("摘录", moved.Excerpt);
        Assert.Equal("备注", moved.Note);
    }

}

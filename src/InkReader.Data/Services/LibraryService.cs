using System.IO;
using InkReader.Core.EncodingDetection;
using InkReader.Core.IO;
using InkReader.Core.Toc;
using InkReader.Data;
using InkReader.Data.Cache;
using InkReader.Data.Models;
using InkReader.Data.Repositories;

namespace InkReader.Data.Services;

/// <summary>
/// 书库门面：组合数据库与各仓储，向上暴露书架/打开/进度/设置四类操作。
/// 打开书籍时优先走章节索引缓存（file_stamp 校验），命中即跳过全文扫描。
/// </summary>
public sealed class LibraryService : IAsyncDisposable
{
    private readonly AppDatabase _db;
    private readonly BookRepository _books;
    private readonly ProgressRepository _progress;
    private readonly SettingsRepository _settings;
    private readonly ChapterIndexCache _cache;
    private readonly BookmarkRepository _bookmarks;

    private LibraryService(AppDatabase db)
    {
        _db = db;
        _books = new BookRepository(db);
        _progress = new ProgressRepository(db);
        _settings = new SettingsRepository(db);
        _cache = new ChapterIndexCache(db);
        _bookmarks = new BookmarkRepository(db);
    }

    public static LibraryService OpenDefault() => new(new AppDatabase(AppDatabase.DefaultPath()));

    /// <summary>测试注入用。</summary>
    public static LibraryService OpenAt(string dbPath) => new(new AppDatabase(dbPath));

    // ---- 书架 ----

    public async Task<List<BookRecord>> GetShelfAsync(CancellationToken ct = default)
        => await _books.ListAsync(ct);

    public async Task RemoveFromShelfAsync(long bookId, CancellationToken ct = default)
        => await _books.RemoveAsync(bookId, ct);

    /// <summary>
    /// 打开书籍：先登记/更新元数据，再解析本书生效的目录规则；带规则指纹尝试章节缓存，
    /// 未命中则按规则全文扫描建索引并回写缓存。不传解析器时使用内置默认目录规则。
    /// </summary>
    public async Task<(BookContext Ctx, long BookId, bool FromCache)> OpenBookAsync(
        string filePath, IProgress<float>? progress = null, CancellationToken ct = default,
        Func<long, Task<TocRuleEngine>>? tocRuleResolver = null)
    {
        var fi = new FileInfo(filePath);
        long bookId = await _books.UpsertAsync(filePath, fi.Name, fi.Length, 0, null, ct);
        var tocRules = tocRuleResolver is null ? TocRuleEngine.Default : await tocRuleResolver(bookId);

        var cached = await _cache.TryGetAsync(bookId, filePath, tocRules.Fingerprint, ct);
        if (cached.HasValue)
        {
            var ctx = BookLoader.OpenWithIndex(filePath, cached.Value.Detection, cached.Value.Index);
            await _books.UpsertAsync(filePath, fi.Name, fi.Length, ctx.Index.TotalChars,
                cached.Value.Detection.Encoding.WebName, ct);
            await _books.TouchLastReadAsync(bookId, ct);
            return (ctx, bookId, FromCache: true);
        }

        var detected = EncodingDetector.Detect(filePath);
        var fresh = await Task.Run(() => BookLoader.Open(filePath, detected, progress, ct, tocRules), ct);
        await _books.UpsertAsync(filePath, fi.Name, fi.Length, fresh.Index.TotalChars,
            detected.Encoding.WebName, ct);
        await _cache.SaveAsync(bookId, filePath, detected, fresh.Index, ct);
        await _books.TouchLastReadAsync(bookId, ct);
        return (fresh, bookId, FromCache: false);
    }

    /// <summary>
    /// 目录规则变化后按新规则重建当前书的章节索引并覆盖缓存（不读缓存）。
    /// 文件级偏移基准不变，调用方负责按全局字符偏移恢复阅读位置与书签。
    /// </summary>
    public async Task<BookContext> ReindexBookAsync(long bookId, string filePath,
        EncodingDetectionResult detection, TocRuleEngine rules,
        IProgress<float>? progress = null, CancellationToken ct = default)
    {
        var fresh = await Task.Run(() => BookLoader.Open(filePath, detection, progress, ct, rules), ct);
        await _cache.SaveAsync(bookId, filePath, detection, fresh.Index, ct);
        return fresh;
    }

    // ---- 进度 ----

    public async Task SaveProgressAsync(long bookId, ProgressSnapshot snapshot, CancellationToken ct = default)
    {
        await _progress.SaveAsync(bookId, snapshot, ct);
        await _books.TouchLastReadAsync(bookId, ct);
    }

    public async Task<ProgressSnapshot?> LoadProgressAsync(long bookId, CancellationToken ct = default)
        => await _progress.LoadAsync(bookId, ct);

    // ---- 书签 ----

    public async Task<long> AddBookmarkAsync(long bookId, int chapterIndex, long charOffset,
        string? excerpt, string? note, CancellationToken ct = default)
        => await _bookmarks.AddAsync(bookId, chapterIndex, charOffset, excerpt, note, ct);

    public async Task<List<BookmarkRecord>> GetBookmarksAsync(long bookId, CancellationToken ct = default)
        => await _bookmarks.ListAsync(bookId, ct);

    /// <summary>目录规则变化、索引重建后按新的章序号与章内偏移更新书签位置。</summary>
    public async Task UpdateBookmarkPositionAsync(long bookmarkId, int chapterIndex, long charOffset,
        CancellationToken ct = default)
        => await _bookmarks.UpdatePositionAsync(bookmarkId, chapterIndex, charOffset, ct);

    public async Task RemoveBookmarkAsync(long bookmarkId, CancellationToken ct = default)
        => await _bookmarks.RemoveAsync(bookmarkId, ct);

    // ---- 设置 ----

    public async Task<T?> GetSettingAsync<T>(string key, CancellationToken ct = default)
        => await _settings.LoadAsync<T>(key, ct);

    public async Task SaveSettingAsync<T>(string key, T value, CancellationToken ct = default)
        => await _settings.SaveAsync(key, value, ct);

    public ValueTask DisposeAsync() => _db.DisposeAsync();
}

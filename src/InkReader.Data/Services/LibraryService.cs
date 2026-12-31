using System.IO;
using InkReader.Core.Chaptering;
using InkReader.Core.EncodingDetection;
using InkReader.Core.IO;
using InkReader.Core.Toc;
using InkReader.Data;
using InkReader.Data.Cache;
using InkReader.Data.Models;
using InkReader.Data.Repositories;

namespace InkReader.Data.Services;

/// <summary>单本书静默导入结果。</summary>
public readonly record struct BookImportResult(long BookId, bool IsNew);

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
    private readonly ShelfRepository _shelves;

    private LibraryService(AppDatabase db)
    {
        _db = db;
        _books = new BookRepository(db);
        _progress = new ProgressRepository(db);
        _settings = new SettingsRepository(db);
        _cache = new ChapterIndexCache(db);
        _bookmarks = new BookmarkRepository(db);
        _shelves = new ShelfRepository(db);
    }

    public static LibraryService OpenDefault() => new(new AppDatabase(AppDatabase.DefaultPath()));

    /// <summary>测试注入用。</summary>
    public static LibraryService OpenAt(string dbPath) => new(new AppDatabase(dbPath));

    /// <summary>自定义封面托管目录（与数据库同级，测试库自动隔离）。</summary>
    public string CoversDirectory => Path.Combine(
        Path.GetDirectoryName(_db.DatabasePath) ?? ".", "covers");

    // ---- 书架 ----

    public async Task<List<BookRecord>> GetShelfAsync(CancellationToken ct = default)
        => await _books.ListAsync(ct);

    public async Task<BookRecord?> FindBookByIdAsync(long bookId, CancellationToken ct = default)
        => await _books.FindByIdAsync(bookId, ct);

    public async Task UpdateBookMetadataAsync(long bookId, string? author, string? description,
        CancellationToken ct = default)
        => await _books.UpdateMetadataAsync(bookId, author, description, ct);

    public async Task UpdateBookCoverAsync(long bookId, string? coverPath, CancellationToken ct = default)
        => await _books.UpdateCoverPathAsync(bookId, coverPath, ct);

    public async Task RemoveFromShelfAsync(long bookId, CancellationToken ct = default)
    {
        var existing = await _books.FindByIdAsync(bookId, ct);
        await _books.RemoveAsync(bookId, ct);
        TryDeleteManagedCoverFile(existing?.CoverPath);
    }

    private void TryDeleteManagedCoverFile(string? coverPath)
    {
        if (string.IsNullOrWhiteSpace(coverPath)) return;
        try
        {
            string dir = Path.GetFullPath(CoversDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(coverPath);
            if (full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                File.Delete(full);
        }
        catch
        {
            // 清理托管封面失败不阻塞删书主流程，绝不碰源 TXT
        }
    }

    /// <summary>
    /// 详情页加载书籍目录：优先读缓存，未命中则后台识别并写缓存；不修改最近阅读时间。
    /// </summary>
    public async Task<ChapterIndex> LoadOrBuildChapterIndexAsync(
        long bookId, string filePath, TocRuleEngine tocRules, CancellationToken ct = default)
    {
        var cached = await _cache.TryGetAsync(bookId, filePath, tocRules.Fingerprint, ct);
        if (cached.HasValue)
            return cached.Value.Index;

        var (detected, fresh) = await Task.Run(() =>
        {
            var det = EncodingDetector.Detect(filePath);
            var ctx = BookLoader.Open(filePath, det, null, ct, tocRules);
            return (det, ctx);
        }, ct);

        await _cache.SaveAsync(bookId, filePath, detected, fresh.Index, ct);
        return fresh.Index;
    }

    // ---- 自定义书架与归属 ----

    public async Task<List<ShelfRecord>> ListShelvesAsync(CancellationToken ct = default)
        => await _shelves.ListAsync(ct);

    public async Task<ShelfRecord?> FindShelfByNameAsync(string name, CancellationToken ct = default)
        => await _shelves.FindByNameAsync(name, ct);

    /// <summary>校验书架名；返回 null 表示合法，否则返回界面错误文案。</summary>
    public async Task<string?> ValidateShelfNameAsync(string? name, long? excludeId = null, CancellationToken ct = default)
        => await _shelves.ValidateNameAsync(name, excludeId, ct);

    public async Task<ShelfRecord> CreateShelfAsync(string name, CancellationToken ct = default)
        => await _shelves.CreateAsync(name, ct);

    /// <summary>重命名为完全相同的名字时直接返回当前书架，不写库。</summary>
    public async Task<ShelfRecord?> RenameShelfAsync(long shelfId, string name, CancellationToken ct = default)
    {
        var current = await _shelves.FindByIdAsync(shelfId, ct);
        if (current is null) return null;
        if (string.Equals(current.Name, name.Trim(), StringComparison.Ordinal)) return current;
        return await _shelves.RenameAsync(shelfId, name, ct);
    }

    /// <summary>删除书架及其归属，不删除书与阅读数据。</summary>
    public async Task DeleteShelfAsync(long shelfId, CancellationToken ct = default)
        => await _shelves.DeleteAsync(shelfId, ct);

    /// <summary>把书加入书架（幂等，重复加入不产生重复卡片）。</summary>
    public async Task<bool> AddBookToShelfAsync(long shelfId, long bookId, CancellationToken ct = default)
        => await _shelves.AddBookAsync(shelfId, bookId, ct);

    /// <summary>仅取消该书架的归属，不删除书籍与阅读数据。</summary>
    public async Task<bool> RemoveBookFromShelfAsync(long shelfId, long bookId, CancellationToken ct = default)
        => await _shelves.RemoveBookAsync(shelfId, bookId, ct);

    public async Task<bool> IsBookInShelfAsync(long shelfId, long bookId, CancellationToken ct = default)
        => await _shelves.ContainsBookAsync(shelfId, bookId, ct);

    public async Task<int> CountBooksInShelfAsync(long shelfId, CancellationToken ct = default)
        => await _shelves.CountBooksAsync(shelfId, ct);

    /// <summary>
    /// 取某个书架视图下的全部书籍。<paramref name="shelfId"/> 为 null 时取「全部书籍」，
    /// 此时每本书的加入时间为导入书库的时间；自定义书架取归属加入时间。
    /// </summary>
    public async Task<List<ShelfBookEntry>> GetShelfEntriesAsync(long? shelfId, CancellationToken ct = default)
        => shelfId is { } id
            ? await _shelves.ListEntriesAsync(id, ct)
            : (await _books.ListAsync(ct)).Select(b => new ShelfBookEntry(b, b.AddedAt)).ToList();

    public async Task<List<long>> GetShelfIdsForBookAsync(long bookId, CancellationToken ct = default)
        => await _shelves.ShelfIdsForBookAsync(bookId, ct);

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
    /// 静默导入一本书（不打开阅读、不写入最近阅读时间）：
    /// 已存在同路径记录时幂等跳过并保留原进度与阅读时间；新书先解析编码与章节索引再写库与缓存。
    /// </summary>
    public async Task<BookImportResult> ImportBookAsync(
        string filePath, CancellationToken ct = default, TocRuleEngine? tocRules = null)
    {
        string fullPath = Path.GetFullPath(filePath);
        var existing = await _books.FindByPathAsync(fullPath, ct);
        if (existing is not null)
            return new BookImportResult(existing.Id, IsNew: false);

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("找不到要导入的 TXT 文件。", fullPath);

        var fi = new FileInfo(fullPath);
        var rules = tocRules ?? TocRuleEngine.Default;
        var (detected, fresh) = await Task.Run(() =>
        {
            var det = EncodingDetector.Detect(fullPath);
            var ctx = BookLoader.Open(fullPath, det, null, ct, rules);
            return (det, ctx);
        }, ct);

        long bookId = await _books.UpsertAsync(fullPath, fi.Name, fi.Length, fresh.Index.TotalChars,
            detected.Encoding.WebName, ct, touchLastRead: false);
        await _cache.SaveAsync(bookId, fullPath, detected, fresh.Index, ct);
        return new BookImportResult(bookId, IsNew: true);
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

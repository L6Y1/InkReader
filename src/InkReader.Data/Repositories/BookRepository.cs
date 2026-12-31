using System.Data;
using InkReader.Data.Models;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Repositories;

/// <summary>书架仓储：按文件路径 upsert、列表（含进度）、删除。时间统一存 Unix 毫秒。</summary>
public sealed class BookRepository(AppDatabase db)
{
    internal const string SelectColumns =
        "b.id, b.file_path, b.title, b.file_size, b.total_chars, b.encoding_name, " +
        "b.added_at, b.last_read_at, p.chapter_index, p.chapter_char_offset, p.percent, p.updated_at, " +
        "b.author, b.description, b.cover_path";

    private const string SelectSql = $"""
        SELECT {SelectColumns}
        FROM book b
        LEFT JOIN reading_progress p ON p.book_id = b.id
        """;

    /// <summary>登记或更新书籍元数据，返回书籍 ID（已存在则更新标题/大小/总字符数/编码）。</summary>
    public async Task<long> UpsertAsync(string filePath, string title, long fileSize,
        long totalChars, string? encodingName, CancellationToken ct = default, bool touchLastRead = true)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO book (file_path, title, file_size, total_chars, encoding_name, added_at, last_read_at)
            VALUES ($path, $title, $size, $chars, $enc, $now, $lastRead)
            ON CONFLICT(file_path) DO UPDATE SET
                title = excluded.title,
                file_size = excluded.file_size,
                total_chars = excluded.total_chars,
                encoding_name = excluded.encoding_name
            RETURNING id;
            """;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        cmd.Parameters.AddWithValue("$path", filePath);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$size", fileSize);
        cmd.Parameters.AddWithValue("$chars", totalChars);
        cmd.Parameters.AddWithValue("$enc", (object?)encodingName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$lastRead", touchLastRead ? now : DBNull.Value);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return (long)(result ?? throw new InvalidOperationException("书籍登记失败。"));
    }

    /// <summary>书架列表：按最近阅读时间倒序，未读过的排最后（按加入时间倒序）。</summary>
    public async Task<List<BookRecord>> ListAsync(CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = SelectSql + "\nORDER BY COALESCE(b.last_read_at, 0) DESC, b.added_at DESC;";
        return await ReadAllAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<BookRecord?> FindByPathAsync(string filePath, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = SelectSql + "\nWHERE b.file_path = $path;";
        cmd.Parameters.AddWithValue("$path", filePath);
        var list = await ReadAllAsync(cmd, ct).ConfigureAwait(false);
        return list.Count > 0 ? list[0] : null;
    }

    public async Task<BookRecord?> FindByIdAsync(long id, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = SelectSql + "\nWHERE b.id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var list = await ReadAllAsync(cmd, ct).ConfigureAwait(false);
        return list.Count > 0 ? list[0] : null;
    }

    public async Task TouchLastReadAsync(long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE book SET last_read_at = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$id", bookId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>更新用户自定义的作者与简介（null 表示清空）。</summary>
    public async Task UpdateMetadataAsync(long bookId, string? author, string? description,
        CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE book SET author = $author, description = $description WHERE id = $id;";
        cmd.Parameters.AddWithValue("$author", (object?)author ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$description", (object?)description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", bookId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>更新用户自定义封面路径（null 表示恢复默认封面）。</summary>
    public async Task UpdateCoverPathAsync(long bookId, string? coverPath, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE book SET cover_path = $cover WHERE id = $id;";
        cmd.Parameters.AddWithValue("$cover", (object?)coverPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", bookId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>从书架移除（级联删除进度、书签、章节缓存）。源文件不受影响。</summary>
    public async Task RemoveAsync(long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM book WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", bookId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<BookRecord>> ReadAllAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<BookRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add(Map(reader));
        return list;
    }

    internal static BookRecord Map(IDataRecord r)
    {
        ProgressSnapshot? progress = r.IsDBNull(8) ? null : new ProgressSnapshot(
            ChapterIndex: r.GetInt32(8),
            ChapterCharOffset: r.GetInt64(9),
            Percent: r.GetDouble(10),
            UpdatedAt: DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(11)));

        return new BookRecord(
            Id: r.GetInt64(0),
            FilePath: r.GetString(1),
            Title: r.IsDBNull(2) ? Path.GetFileName(r.GetString(1)) : r.GetString(2),
            FileSize: r.GetInt64(3),
            TotalChars: r.GetInt64(4),
            EncodingName: r.IsDBNull(5) ? null : r.GetString(5),
            AddedAt: DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6)),
            LastReadAt: r.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(7)),
            Progress: progress,
            Author: r.IsDBNull(12) ? null : r.GetString(12),
            Description: r.IsDBNull(13) ? null : r.GetString(13),
            CoverPath: r.IsDBNull(14) ? null : r.GetString(14));
    }
}

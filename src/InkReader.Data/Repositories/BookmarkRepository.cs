using Microsoft.Data.Sqlite;

namespace InkReader.Data.Repositories;

/// <summary>书签条目（字符级定位：章节 + 章内全局字符偏移 + 摘录）。</summary>
public sealed record BookmarkRecord(
    long Id,
    long BookId,
    int ChapterIndex,
    long CharOffset,
    string? Excerpt,
    string? Note,
    DateTimeOffset CreatedAt);

/// <summary>书签仓储。</summary>
public sealed class BookmarkRepository(AppDatabase db)
{
    public async Task<long> AddAsync(long bookId, int chapterIndex, long charOffset,
        string? excerpt, string? note, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO bookmark (book_id, chapter_index, char_offset, excerpt, note, created_at)
            VALUES ($book, $ch, $off, $excerpt, $note, $now)
            RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$book", bookId);
        cmd.Parameters.AddWithValue("$ch", chapterIndex);
        cmd.Parameters.AddWithValue("$off", charOffset);
        cmd.Parameters.AddWithValue("$excerpt", (object?)excerpt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return (long)(result ?? throw new InvalidOperationException("书签创建失败。"));
    }

    public async Task<List<BookmarkRecord>> ListAsync(long bookId, CancellationToken ct = default)
    {
        var list = new List<BookmarkRecord>();
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, book_id, chapter_index, char_offset, excerpt, note, created_at
            FROM bookmark WHERE book_id = $book
            ORDER BY char_offset;
            """;
        cmd.Parameters.AddWithValue("$book", bookId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BookmarkRecord(
                Id: reader.GetInt64(0),
                BookId: reader.GetInt64(1),
                ChapterIndex: reader.GetInt32(2),
                CharOffset: reader.GetInt64(3),
                Excerpt: reader.IsDBNull(4) ? null : reader.GetString(4),
                Note: reader.IsDBNull(5) ? null : reader.GetString(5),
                CreatedAt: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6))));
        }
        return list;
    }

    /// <summary>目录重建后按新的章序号与章内偏移更新书签位置（保持同一段原文）。</summary>
    public async Task UpdatePositionAsync(long bookmarkId, int chapterIndex, long charOffset,
        CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "UPDATE bookmark SET chapter_index = $ch, char_offset = $off WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", bookmarkId);
        cmd.Parameters.AddWithValue("$ch", chapterIndex);
        cmd.Parameters.AddWithValue("$off", charOffset);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(long bookmarkId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM bookmark WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", bookmarkId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

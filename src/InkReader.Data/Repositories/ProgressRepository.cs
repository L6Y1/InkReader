using InkReader.Data.Models;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Repositories;

/// <summary>阅读进度仓储：全局字符偏移 → 章节定位由 Core 层负责，这里只按章节下标+章内偏移落盘。</summary>
public sealed class ProgressRepository(AppDatabase db)
{
    public async Task SaveAsync(long bookId, ProgressSnapshot progress, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO reading_progress (book_id, chapter_index, chapter_char_offset, percent, updated_at)
            VALUES ($book, $ch, $off, $pct, $now)
            ON CONFLICT(book_id) DO UPDATE SET
                chapter_index = excluded.chapter_index,
                chapter_char_offset = excluded.chapter_char_offset,
                percent = excluded.percent,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$book", bookId);
        cmd.Parameters.AddWithValue("$ch", progress.ChapterIndex);
        cmd.Parameters.AddWithValue("$off", progress.ChapterCharOffset);
        cmd.Parameters.AddWithValue("$pct", progress.Percent);
        cmd.Parameters.AddWithValue("$now", progress.UpdatedAt.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ProgressSnapshot?> LoadAsync(long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT chapter_index, chapter_char_offset, percent, updated_at
            FROM reading_progress WHERE book_id = $book;
            """;
        cmd.Parameters.AddWithValue("$book", bookId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new ProgressSnapshot(
            ChapterIndex: reader.GetInt32(0),
            ChapterCharOffset: reader.GetInt64(1),
            Percent: reader.GetDouble(2),
            UpdatedAt: DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)));
    }
}

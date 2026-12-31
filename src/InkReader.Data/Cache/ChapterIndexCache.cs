using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.EncodingDetection;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Cache;

/// <summary>文件印记：大小 + 最后修改时间，用于判断章节索引缓存是否仍然有效。</summary>
public static class FileStamp
{
    public static string Compute(string filePath)
    {
        var fi = new FileInfo(filePath);
        return $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
    }

    public static bool IsValid(string filePath, string? stamp)
        => stamp != null && stamp == Compute(filePath);
}

/// <summary>缓存命中结果：编码信息 + 物化后的章节索引。</summary>
public readonly record struct CachedIndex(EncodingDetectionResult Detection, ChapterIndex Index);

/// <summary>
/// 章节索引缓存：以 file_stamp 校验有效性，命中后还原 ChapterIndex 与编码信息，
/// 打开同一本书时跳过秒级的全文扫描（索引耗时从 ~100ms 降到 &lt;5ms）。
/// </summary>
public sealed class ChapterIndexCache(AppDatabase db)
{
    /// <summary>
    /// 缓存命中时返回编码与重建的索引；未命中、文件已变更或目录规则指纹不一致返回 null。
    /// <paramref name="expectedRulesFingerprint"/> 为 null 时不校验指纹（仅用于直接读取缓存的测试）。
    /// </summary>
    public async Task<CachedIndex?> TryGetAsync(long bookId, string filePath,
        string? expectedRulesFingerprint = null, CancellationToken ct = default)
    {
        string? stamp;
        string encName;
        int bomLength;
        string json;
        using (await db.EnterAsync(ct).ConfigureAwait(false))
        {
            await using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = """
                SELECT file_stamp, encoding_name, bom_length, chapters_json
                FROM chapter_index_cache WHERE book_id = $book;
                """;
            cmd.Parameters.AddWithValue("$book", bookId);
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;

            stamp = reader.IsDBNull(0) ? null : reader.GetString(0);
            encName = reader.GetString(1);
            bomLength = reader.GetInt32(2);
            json = reader.GetString(3);
        }

        if (!FileStamp.IsValid(filePath, stamp)) return null;

        // 旧版本缓存（缺少分组 / 版本号）直接按未命中处理，由打开流程重建并覆盖
        if (!Serialization.ChapterIndexSerializer.TryDeserialize(json, out var index) || index is null)
            return null;
        // 目录规则变化后旧索引不可复用：指纹必须与当前生效规则一致
        if (expectedRulesFingerprint is not null
            && !string.Equals(index.RulesFingerprint, expectedRulesFingerprint, StringComparison.Ordinal))
            return null;
        var encoding = Encoding.GetEncoding(encName);
        var detection = new EncodingDetectionResult(encoding, encName, bomLength > 0, bomLength, "缓存");
        return new CachedIndex(detection, index);
    }

    public async Task SaveAsync(long bookId, string filePath, EncodingDetectionResult detection,
        ChapterIndex index, CancellationToken ct = default)
    {
        string json = Serialization.ChapterIndexSerializer.Serialize(index);
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO chapter_index_cache (book_id, file_stamp, encoding_name, bom_length, chapters_json)
            VALUES ($book, $stamp, $enc, $bom, $json)
            ON CONFLICT(book_id) DO UPDATE SET
                file_stamp = excluded.file_stamp,
                encoding_name = excluded.encoding_name,
                bom_length = excluded.bom_length,
                chapters_json = excluded.chapters_json;
            """;
        cmd.Parameters.AddWithValue("$book", bookId);
        cmd.Parameters.AddWithValue("$stamp", FileStamp.Compute(filePath));
        cmd.Parameters.AddWithValue("$enc", detection.Encoding.WebName);
        cmd.Parameters.AddWithValue("$bom", detection.BomLength);
        cmd.Parameters.AddWithValue("$json", json);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM chapter_index_cache WHERE book_id = $book;";
        cmd.Parameters.AddWithValue("$book", bookId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

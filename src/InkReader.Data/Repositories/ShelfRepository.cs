using System.Data;
using InkReader.Data.Models;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Repositories;

/// <summary>书架名称不合法（空、过长、内置名、重名）；Message 即界面错误文案。</summary>
public sealed class ShelfNameException(string message) : Exception(message);

/// <summary>自定义书架与书籍归属仓储。时间统一存 Unix 毫秒。</summary>
public sealed class ShelfRepository(AppDatabase db)
{
    /// <summary>内置总览名，不可用作自定义书架名。</summary>
    public const string AllBooksName = "全部书籍";

    /// <summary>去首尾空白后的名称长度上限（字符）。</summary>
    public const int MaxNameLength = 20;

    private const string JoinedAtColumn = "shelf_added_at";

    private const string EntrySelectSql = $"""
        SELECT {BookRepository.SelectColumns}, sb.added_at AS {JoinedAtColumn}
        FROM shelf_book sb
        JOIN book b ON b.id = sb.book_id
        LEFT JOIN reading_progress p ON p.book_id = b.id
        WHERE sb.shelf_id = $shelfId
        """;

    public async Task<List<ShelfRecord>> ListAsync(CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, created_at FROM shelf ORDER BY created_at ASC, id ASC;";
        var list = new List<ShelfRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new ShelfRecord(
                reader.GetInt64(0),
                reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        return list;
    }

    public async Task<ShelfRecord?> FindByIdAsync(long id, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, created_at FROM shelf WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new ShelfRecord(reader.GetInt64(0), reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)))
            : null;
    }

    public async Task<ShelfRecord?> FindByNameAsync(string name, CancellationToken ct = default)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, created_at FROM shelf WHERE name = $name COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", trimmed);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new ShelfRecord(reader.GetInt64(0), reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)))
            : null;
    }

    /// <summary>校验书架名；返回 null 表示合法，否则返回界面错误文案。</summary>
    public async Task<string?> ValidateNameAsync(string? raw, long? excludeId = null, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        return await ValidateNameLockedAsync(raw, excludeId, ct).ConfigureAwait(false);
    }

    private async Task<string?> ValidateNameLockedAsync(string? raw, long? excludeId, CancellationToken ct)
    {
        string name = (raw ?? string.Empty).Trim();
        if (name.Length == 0) return "请输入书架名称";
        if (name.Length > MaxNameLength) return "书架名称不能超过 20 个字";
        if (string.Equals(name, AllBooksName, StringComparison.Ordinal))
            return "「全部书籍」是内置名称，请换一个名称";

        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT id FROM shelf
            WHERE name = $name COLLATE NOCASE AND ($excludeId IS NULL OR id != $excludeId)
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$excludeId", (object?)excludeId ?? DBNull.Value);
        var found = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return found is not null ? "已有同名书架，请换一个名称" : null;
    }

    /// <summary>新建书架；名称不合法时抛 <see cref="ShelfNameException"/>。</summary>
    public async Task<ShelfRecord> CreateAsync(string name, CancellationToken ct = default)
    {
        string trimmed = (name ?? string.Empty).Trim();
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        if (await ValidateNameLockedAsync(trimmed, null, ct).ConfigureAwait(false) is { } error)
            throw new ShelfNameException(error);

        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO shelf (name, created_at)
            VALUES ($name, $now)
            RETURNING id, name, created_at;
            """;
        cmd.Parameters.AddWithValue("$name", trimmed);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("新建书架失败。");
        return new ShelfRecord(reader.GetInt64(0), reader.GetString(1),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)));
    }

    /// <summary>重命名书架；名称不合法时抛 <see cref="ShelfNameException"/>，书架不存在返回 null。</summary>
    public async Task<ShelfRecord?> RenameAsync(long id, string name, CancellationToken ct = default)
    {
        string trimmed = (name ?? string.Empty).Trim();
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        if (await ValidateNameLockedAsync(trimmed, id, ct).ConfigureAwait(false) is { } error)
            throw new ShelfNameException(error);

        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE shelf SET name = $name WHERE id = $id
            RETURNING id, name, created_at;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$name", trimmed);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new ShelfRecord(reader.GetInt64(0), reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)))
            : null;
    }

    /// <summary>删除书架及其全部归属（书与阅读数据不受影响）。</summary>
    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM shelf WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>把书加入书架；已属于时保持不变，返回是否为新增归属。</summary>
    public async Task<bool> AddBookAsync(long shelfId, long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO shelf_book (shelf_id, book_id, added_at)
            VALUES ($shelfId, $bookId, $now);
            """;
        cmd.Parameters.AddWithValue("$shelfId", shelfId);
        cmd.Parameters.AddWithValue("$bookId", bookId);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    /// <summary>取消一本书在某个书架的归属；返回是否确有移除。</summary>
    public async Task<bool> RemoveBookAsync(long shelfId, long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM shelf_book WHERE shelf_id = $shelfId AND book_id = $bookId;";
        cmd.Parameters.AddWithValue("$shelfId", shelfId);
        cmd.Parameters.AddWithValue("$bookId", bookId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> ContainsBookAsync(long shelfId, long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM shelf_book WHERE shelf_id = $shelfId AND book_id = $bookId LIMIT 1;";
        cmd.Parameters.AddWithValue("$shelfId", shelfId);
        cmd.Parameters.AddWithValue("$bookId", bookId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    public async Task<int> CountBooksAsync(long shelfId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM shelf_book WHERE shelf_id = $shelfId;";
        cmd.Parameters.AddWithValue("$shelfId", shelfId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    public async Task<List<ShelfBookEntry>> ListEntriesAsync(long shelfId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = EntrySelectSql;
        cmd.Parameters.AddWithValue("$shelfId", shelfId);
        var list = new List<ShelfBookEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        int joinedOrdinal = reader.GetOrdinal(JoinedAtColumn);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var book = BookRepository.Map((IDataRecord)reader);
            long joined = reader.GetInt64(joinedOrdinal);
            list.Add(new ShelfBookEntry(book, DateTimeOffset.FromUnixTimeMilliseconds(joined)));
        }
        return list;
    }

    public async Task<List<long>> ShelfIdsForBookAsync(long bookId, CancellationToken ct = default)
    {
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT shelf_id FROM shelf_book WHERE book_id = $bookId ORDER BY shelf_id ASC;";
        cmd.Parameters.AddWithValue("$bookId", bookId);
        var list = new List<long>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add(reader.GetInt64(0));
        return list;
    }
}

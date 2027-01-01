using Microsoft.Data.Sqlite;

namespace InkReader.Data;

/// <summary>
/// 应用数据库：SQLite 连接生命周期 + Schema 初始化（幂等，可重复调用）。
/// 连接串开启 WAL 与外键约束；构造函数接受路径以便测试注入临时库。
/// </summary>
public sealed class AppDatabase : IAsyncDisposable, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _mutex = new(1, 1);

    public string DatabasePath { get; }

    public AppDatabase(string dbPath)
    {
        DatabasePath = Path.GetFullPath(dbPath);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
        };
        _connection = new SqliteConnection(builder.ConnectionString);
        _connection.Open();

        using var pragma = _connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();

        InitSchema();
    }

    public SqliteConnection Connection => _connection;

    /// <summary>
    /// 获取共享 SQLite 连接的异步互斥访问权（不可重入，同一方法内请勿嵌套调用）。
    /// 不在 Dispose 中释放 _mutex，避免后台未等待任务收尾时抛 ObjectDisposedException。
    /// </summary>
    internal async ValueTask<LockScope> EnterAsync(CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        return new LockScope(_mutex);
    }

    internal readonly struct LockScope(SemaphoreSlim mutex) : IDisposable
    {
        public void Dispose() => mutex.Release();
    }

    /// <summary>生产环境默认数据库路径（%LOCALAPPDATA%\InkReader\inkreader.db）。</summary>
    public static string DefaultPath()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InkReader");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "inkreader.db");
    }

    private void InitSchema()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS book (
                id            INTEGER PRIMARY KEY,
                file_path     TEXT UNIQUE NOT NULL,
                title         TEXT,
                file_size     INTEGER,
                total_chars   INTEGER,
                encoding_name TEXT,
                added_at      INTEGER,
                last_read_at  INTEGER,
                author        TEXT,
                description   TEXT,
                cover_path    TEXT
            );

            CREATE TABLE IF NOT EXISTS reading_progress (
                book_id             INTEGER PRIMARY KEY REFERENCES book(id) ON DELETE CASCADE,
                chapter_index       INTEGER NOT NULL,
                chapter_char_offset INTEGER NOT NULL,
                percent             REAL,
                updated_at          INTEGER
            );

            CREATE TABLE IF NOT EXISTS bookmark (
                id            INTEGER PRIMARY KEY,
                book_id       INTEGER NOT NULL REFERENCES book(id) ON DELETE CASCADE,
                chapter_index INTEGER NOT NULL,
                char_offset   INTEGER NOT NULL,
                excerpt       TEXT,
                note          TEXT,
                created_at    INTEGER
            );

            CREATE TABLE IF NOT EXISTS settings (
                key   TEXT PRIMARY KEY,
                value TEXT
            );

            CREATE TABLE IF NOT EXISTS chapter_index_cache (
                book_id       INTEGER PRIMARY KEY REFERENCES book(id) ON DELETE CASCADE,
                file_stamp    TEXT,
                encoding_name TEXT,
                bom_length    INTEGER,
                chapters_json TEXT
            );

            CREATE TABLE IF NOT EXISTS shelf (
                id          INTEGER PRIMARY KEY,
                name        TEXT NOT NULL COLLATE NOCASE UNIQUE,
                created_at  INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS shelf_book (
                shelf_id    INTEGER NOT NULL REFERENCES shelf(id) ON DELETE CASCADE,
                book_id     INTEGER NOT NULL REFERENCES book(id) ON DELETE CASCADE,
                added_at    INTEGER NOT NULL,
                PRIMARY KEY (shelf_id, book_id)
            );

            CREATE INDEX IF NOT EXISTS idx_bookmark_book ON bookmark(book_id);
            CREATE INDEX IF NOT EXISTS idx_shelf_book_book ON shelf_book(book_id);
            """;
        cmd.ExecuteNonQuery();
        EnsureBookMetadataColumns();
    }

    private void EnsureBookMetadataColumns()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = _connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(book);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
                existing.Add(reader.GetString(1));
        }

        foreach (string col in new[] { "author", "description", "cover_path" })
        {
            if (existing.Contains(col)) continue;
            using var alter = _connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE book ADD COLUMN {col} TEXT;";
            alter.ExecuteNonQuery();
        }
    }

    public void Dispose() => _connection.Dispose();

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}

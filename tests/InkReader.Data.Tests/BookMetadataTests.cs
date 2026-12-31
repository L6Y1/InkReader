using System.Text;
using InkReader.Core.Toc;
using InkReader.Data;
using InkReader.Data.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace InkReader.Data.Tests;

public sealed class BookMetadataTests
{
    [Fact]
    public async Task LegacySchema_MigratesMetadataColumnsIdempotently()
    {
        using var ws = new TempWorkspace();
        string dbPath = Path.Combine(ws.Dir, "legacy.db");

        // 模拟旧版 book 表（无 author / description / cover_path 列）
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE book (
                    id            INTEGER PRIMARY KEY,
                    file_path     TEXT UNIQUE NOT NULL,
                    title         TEXT,
                    file_size     INTEGER,
                    total_chars   INTEGER,
                    encoding_name TEXT,
                    added_at      INTEGER,
                    last_read_at  INTEGER
                );
                INSERT INTO book (file_path, title, file_size, total_chars, added_at)
                VALUES ('C:\dummy\a.txt', 'a.txt', 100, 50, 1000);
                """;
            cmd.ExecuteNonQuery();
        }

        await using var lib = LibraryService.OpenAt(dbPath);
        var books = await lib.GetShelfAsync();
        Assert.Single(books);
        Assert.Null(books[0].Author);
        Assert.Null(books[0].Description);
        Assert.Null(books[0].CoverPath);

        await lib.UpdateBookMetadataAsync(books[0].Id, "张三", "测试简介");
        await lib.UpdateBookCoverAsync(books[0].Id, @"C:\covers\a.png");

        var updated = await lib.FindBookByIdAsync(books[0].Id);
        Assert.NotNull(updated);
        Assert.Equal("张三", updated!.Author);
        Assert.Equal("测试简介", updated.Description);
        Assert.Equal(@"C:\covers\a.png", updated.CoverPath);
    }

    [Fact]
    public async Task RemoveBook_DeletesManagedCoverOnly_AndKeepsSourceTxt()
    {
        using var ws = new TempWorkspace();
        string dbPath = Path.Combine(ws.Dir, "test.db");
        string bookPath = Path.Combine(ws.Dir, "sample.txt");
        File.WriteAllText(bookPath, "第一章 开端\r\n正文内容。\r\n", new UTF8Encoding(false));

        await using var lib = LibraryService.OpenAt(dbPath);
        var imported = await lib.ImportBookAsync(bookPath);

        Directory.CreateDirectory(lib.CoversDirectory);
        string managedCover = Path.Combine(lib.CoversDirectory, "book_test.png");
        File.WriteAllBytes(managedCover, [1, 2, 3, 4]);
        await lib.UpdateBookCoverAsync(imported.BookId, managedCover);

        await lib.RemoveFromShelfAsync(imported.BookId);

        Assert.False(File.Exists(managedCover));
        Assert.True(File.Exists(bookPath));
        Assert.Null(await lib.FindBookByIdAsync(imported.BookId));
    }

    [Fact]
    public async Task LoadOrBuildChapterIndex_DoesNotTouchLastReadAt()
    {
        using var ws = new TempWorkspace();
        string dbPath = Path.Combine(ws.Dir, "test.db");
        string bookPath = Path.Combine(ws.Dir, "toc.txt");
        File.WriteAllText(bookPath, "第一章 甲\r\n内容一。\r\n\r\n第二章 乙\r\n内容二。\r\n", new UTF8Encoding(false));

        await using var lib = LibraryService.OpenAt(dbPath);
        var imported = await lib.ImportBookAsync(bookPath);
        var before = await lib.FindBookByIdAsync(imported.BookId);
        Assert.Null(before!.LastReadAt);

        var index = await lib.LoadOrBuildChapterIndexAsync(imported.BookId, bookPath, TocRuleEngine.Default);
        Assert.True(index.Chapters.Count >= 2);

        var after = await lib.FindBookByIdAsync(imported.BookId);
        Assert.Null(after!.LastReadAt);
    }
}

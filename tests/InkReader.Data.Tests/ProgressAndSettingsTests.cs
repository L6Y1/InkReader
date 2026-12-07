using InkReader.Data.Models;
using InkReader.Data.Repositories;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Tests;

public class ProgressAndSettingsTests
{
    [Fact]
    public async Task Progress_SaveLoad_RoundTrip()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var books = new BookRepository(db);
        var progress = new ProgressRepository(db);

        long id = await books.UpsertAsync("/books/a.txt", "A", 1, 1, null);
        var now = DateTimeOffset.UtcNow;
        await progress.SaveAsync(id, new ProgressSnapshot(7, 3456, 12.34, now));

        var loaded = await progress.LoadAsync(id);
        Assert.NotNull(loaded);
        Assert.Equal(7, loaded.ChapterIndex);
        Assert.Equal(3456, loaded.ChapterCharOffset);
        Assert.Equal(12.34, loaded.Percent, precision: 6);
        Assert.Equal(now.ToUnixTimeMilliseconds(), loaded.UpdatedAt.ToUnixTimeMilliseconds());

        // 再次保存应覆盖而非报错
        await progress.SaveAsync(id, new ProgressSnapshot(8, 0, 20.0, now));
        Assert.Equal(8, (await progress.LoadAsync(id))!.ChapterIndex);
    }

    [Fact]
    public async Task Settings_RoundTrip()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var settings = new SettingsRepository(db);

        await settings.SaveAsync("reader.font_size", 20);
        await settings.SaveAsync("reader.theme", "dark");
        await settings.SaveAsync("reader.window", new WindowSize(1100, 720));

        Assert.Equal(20, await settings.LoadAsync<int>("reader.font_size"));
        Assert.Equal("dark", await settings.LoadAsync<string>("reader.theme"));
        Assert.Equal(1100, (await settings.LoadAsync<WindowSize>("reader.window"))!.Width);
    }

    [Fact]
    public async Task Settings_CorruptValue_FallsBackToDefault()
    {
        using var ws = new TempWorkspace();
        await using var db = new AppDatabase(ws.DbPath);
        var settings = new SettingsRepository(db);

        await settings.SaveAsync("reader.font_size", 20);

        // 直接写入非法 JSON 模拟配置损坏
        await using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE settings SET value = '{broken' WHERE key = 'reader.font_size';";
            await cmd.ExecuteNonQueryAsync();
        }

        Assert.Equal(0, await settings.LoadAsync<int>("reader.font_size")); // 回退 default(int)
    }

    private sealed record WindowSize(int Width, int Height);
}

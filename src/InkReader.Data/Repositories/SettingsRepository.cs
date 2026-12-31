using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace InkReader.Data.Repositories;

/// <summary>设置仓储：key-value，value 为 JSON 序列化结果（settings 表）。</summary>
public sealed class SettingsRepository(AppDatabase db)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public async Task SaveAsync<T>(string key, T value, CancellationToken ct = default)
    {
        string json = JsonSerializer.Serialize(value, Options);
        using var _ = await db.EnterAsync(ct).ConfigureAwait(false);
        await using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", json);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<T?> LoadAsync<T>(string key, CancellationToken ct = default)
    {
        object? raw;
        using (await db.EnterAsync(ct).ConfigureAwait(false))
        {
            await using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            raw = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }
        if (raw is not string json) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return default; // 配置损坏时回退默认值，不阻塞启动
        }
    }
}

using System.Security.Cryptography;
using System.Text;

namespace InkReader.Speech;

/// <summary>
/// 文件缓存：<c>{root}/analysis</c> 存分析 JSON，<c>{root}/audio</c> 存 mp3。
/// 文件名是键的 SHA-256，按前两位分目录，避免单目录堆积过多文件。
/// 写入先落 .tmp 再改名，进程中途退出不会留下半个文件。
/// </summary>
public sealed class FileSpeechCache : ISpeechCache
{
    private readonly string _analysisDir;
    private readonly string _audioDir;

    public FileSpeechCache(string rootDir)
    {
        RootDir = rootDir;
        _analysisDir = Path.Combine(rootDir, "analysis");
        _audioDir = Path.Combine(rootDir, "audio");
    }

    public string RootDir { get; }

    public async Task<byte[]?> GetAudioAsync(string key, CancellationToken ct = default)
        => await ReadAsync(PathFor(_audioDir, key, ".mp3"), ct).ConfigureAwait(false);

    public Task PutAudioAsync(string key, byte[] data, CancellationToken ct = default)
        => WriteAsync(PathFor(_audioDir, key, ".mp3"), data, ct);

    public async Task<string?> GetAnalysisAsync(string key, CancellationToken ct = default)
    {
        byte[]? bytes = await ReadAsync(PathFor(_analysisDir, key, ".json"), ct).ConfigureAwait(false);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public async Task PutAnalysisAsync(string key, string json, CancellationToken ct = default)
        => await WriteAsync(PathFor(_analysisDir, key, ".json"), Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);

    public Task ClearAsync(CancellationToken ct = default)
    {
        foreach (string dir in new[] { _analysisDir, _audioDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                try { File.Delete(file); } catch (IOException) { /* 正在读取的缓存文件可以留着 */ }
            }
        }
        return Task.CompletedTask;
    }

    public long GetSizeBytes()
    {
        long total = 0;
        foreach (string dir in new[] { _analysisDir, _audioDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch (IOException) { /* 文件刚被删掉 */ }
            }
        }
        return total;
    }

    private static string PathFor(string dir, string key, string extension)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        string hex = Convert.ToHexStringLower(hash);   // 64 个字符
        return Path.Combine(dir, hex[..2], hex + extension);
    }

    private static async Task<byte[]?> ReadAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;   // 缓存损坏按未命中处理
        }
    }

    private static async Task WriteAsync(string path, byte[] data, CancellationToken ct)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is not null) Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, data, ct).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }
}

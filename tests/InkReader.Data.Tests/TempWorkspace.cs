using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.IO;

namespace InkReader.Data.Tests;

/// <summary>测试夹具：临时目录内创建数据库与样张 TXT，测试结束后整体清理。</summary>
public sealed class TempWorkspace : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(),
        "inkreader-data-tests-" + Guid.NewGuid().ToString("N")[..8]);

    public string DbPath => Path.Combine(Dir, "test.db");

    public TempWorkspace() => Directory.CreateDirectory(Dir);

    /// <summary>生成带 n 个章节标题的样张 TXT（CRLF、章节间空行，贴近真实小说排版）。</summary>
    public string CreateBook(string name, int chapters, string encodingWebName = "utf-8")
    {
        var sb = new StringBuilder();
        for (int i = 1; i <= chapters; i++)
            sb.Append($"第{i}章 章节标题{i}\r\n")
              .Append($"这是第{i}章的正文内容，用于测试章节索引与缓存还原。{(i + 1000):x} 行补充文本。\r\n")
              .Append("\r\n");
        string path = Path.Combine(Dir, name);
        File.WriteAllText(path, sb.ToString(),
            encodingWebName == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(encodingWebName));
        return path;
    }

    public void TouchFile(string path, string appendContent)
    {
        File.AppendAllText(path, appendContent, Encoding.UTF8);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2)); // 保证 mtime 变化
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); }
        catch { /* 测试进程退出后由 OS 清理临时目录 */ }
    }
}

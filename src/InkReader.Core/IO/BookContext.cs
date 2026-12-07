using System.Text;
using InkReader.Core.Chaptering;

namespace InkReader.Core.IO;

/// <summary>
/// 书籍运行时上下文：持有编码、章节索引，按需加载章节正文。
/// 任意时刻只把请求的章节解码进内存，其余留在磁盘。
/// </summary>
public sealed class BookContext
{
    private const int BufferSize = 1 << 16;

    public string FilePath { get; }
    public Encoding Encoding { get; }
    public int BomLength { get; }
    public ChapterIndex Index { get; }

    internal BookContext(string filePath, Encoding encoding, int bomLength, ChapterIndex index)
    {
        FilePath = filePath;
        Encoding = encoding;
        BomLength = bomLength;
        Index = index;
    }

    /// <summary>按字节偏移范围加载并解码一个章节的完整文本。</summary>
    public async Task<string> LoadChapterTextAsync(int chapterIndex, CancellationToken ct = default)
    {
        var entry = Index.Chapters[chapterIndex];
        await using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        fs.Seek(entry.ByteOffset, SeekOrigin.Begin);

        long remaining = entry.ByteLength;
        var decoder = Encoding.GetDecoder();
        var sb = new StringBuilder((int)Math.Min(entry.CharLength, 1_000_000) + 16);
        var byteBuf = new byte[BufferSize];
        var charBuf = new char[Encoding.GetMaxCharCount(BufferSize)];

        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(byteBuf.Length, remaining);
            int n = await fs.ReadAsync(byteBuf.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (n <= 0) break;
            remaining -= n;

            int consumed = 0;
            while (consumed < n)
            {
                decoder.Convert(byteBuf, consumed, n - consumed, charBuf, 0, charBuf.Length,
                    flush: false, out int bytesUsed, out int charsUsed, out _);
                consumed += bytesUsed;
                if (charsUsed > 0) sb.Append(charBuf, 0, charsUsed);
            }
        }

        decoder.Convert(Array.Empty<byte>(), 0, 0, charBuf, 0, charBuf.Length,
            flush: true, out _, out int finalChars, out _);
        if (finalChars > 0) sb.Append(charBuf, 0, finalChars);

        return sb.ToString();
    }
}

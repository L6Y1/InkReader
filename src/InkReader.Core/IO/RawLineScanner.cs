using System.Text;

namespace InkReader.Core.IO;

/// <summary>扫描到的一行（含其在文件中的字节偏移与字符跨度）。</summary>
/// <param name="ByteOffset">行起始字节偏移。</param>
/// <param name="Text">行内容（已去除行尾 \r\n）。</param>
/// <param name="CharLength">本行在全文中的字符跨度：含行尾换行符（1 字符），文件末无换行的最后一行为实际字符数。CRLF 文件每行计 2。</param>
public readonly record struct ScannedLine(long ByteOffset, string Text, int CharLength);

/// <summary>
/// 字节级流式行扫描器：逐块读取文件并按换行符切分，
/// 同时给出每行的精确字节偏移（供章节按需加载 seek 使用）。
///
/// 支持两类编码的换行识别：
/// - UTF-8 / GB18030 等 ASCII 兼容编码：0x0A 不会出现在多字节序列内部，直接按字节扫描；
/// - UTF-16 LE/BE：在偶对齐边界上匹配 0x000A / 0x0A00。
/// </summary>
public sealed class RawLineScanner
{
    private const int ChunkSize = 1 << 16; // 64 KB

    private readonly string _filePath;
    private readonly Encoding _encoding;
    private readonly int _bomLength;
    private readonly bool _utf16;
    private readonly bool _bigEndian;

    public RawLineScanner(string filePath, Encoding encoding, int bomLength)
    {
        _filePath = filePath;
        _encoding = encoding;
        _bomLength = bomLength;
        string webName = encoding.WebName.ToLowerInvariant();
        _utf16 = webName is "utf-16" or "utf-16le" or "utf-16be" or "unicode";
        _bigEndian = webName == "utf-16be";
    }

    public IEnumerable<ScannedLine> ReadLines(CancellationToken ct = default)
    {
        using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            ChunkSize, FileOptions.SequentialScan);
        fs.Seek(_bomLength, SeekOrigin.Begin);

        long basePos = _bomLength;   // buf[0] 在文件中的绝对位置
        long lineStart = _bomLength; // 当前行起始绝对字节偏移
        var buf = new byte[ChunkSize];
        using var pending = new MemoryStream();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int n = fs.Read(buf, 0, ChunkSize);
            if (n <= 0) break;

            int lineRelStart = 0; // 当前行在 buf 内的相对起点（行可能始于之前的块，此时已并入 pending）
            int i = 0;
            while (i < n)
            {
                if (!FindNewline(buf, i, n, out int nlIdx, out int nlLen)) break;
                string raw = DecodeLine(pending, buf, lineRelStart, nlIdx - lineRelStart);
                yield return new ScannedLine(lineStart, StripCr(raw), raw.Length + 1);
                lineStart = basePos + nlIdx + nlLen;
                lineRelStart = nlIdx + nlLen;
                i = nlIdx + nlLen;
            }

            int remainder = n - lineRelStart;
            if (remainder > 0) pending.Write(buf, lineRelStart, remainder);
            basePos += n;
        }

        // 文件末尾没有换行符的最后一行
        if (pending.Length > 0)
        {
            string raw = _encoding.GetString(pending.ToArray());
            yield return new ScannedLine(lineStart, StripCr(raw), raw.Length);
        }
    }

    private static string StripCr(string s)
        => s.Length > 0 && s[^1] == '\r' ? s[..^1] : s;

    private bool FindNewline(byte[] buf, int from, int end, out int nlIdx, out int nlLen)
    {
        if (!_utf16)
        {
            for (int i = from; i < end; i++)
            {
                if (buf[i] == 0x0A)
                {
                    nlIdx = i;
                    nlLen = 1;
                    return true;
                }
            }
        }
        else
        {
            for (int i = from; i + 1 < end; i += 2)
            {
                bool isNl = _bigEndian
                    ? buf[i] == 0x00 && buf[i + 1] == 0x0A
                    : buf[i] == 0x0A && buf[i + 1] == 0x00;
                if (isNl)
                {
                    nlIdx = i;
                    nlLen = 2;
                    return true;
                }
            }
        }
        nlIdx = -1;
        nlLen = 0;
        return false;
    }

    /// <summary>解码行字节（保留末尾 \r，由调用方按需剥离并统计字符跨度）。</summary>
    private string DecodeLine(MemoryStream pending, byte[] buf, int relStart, int len)
    {
        if (len < 0) len = 0;
        if (pending.Length == 0)
            return _encoding.GetString(buf, relStart, len);

        pending.Write(buf, relStart, len);
        string s = _encoding.GetString(pending.ToArray());
        pending.SetLength(0);
        return s;
    }
}

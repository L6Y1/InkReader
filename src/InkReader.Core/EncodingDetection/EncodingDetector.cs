using System.Text;

namespace InkReader.Core.EncodingDetection;

/// <summary>编码检测结果。</summary>
/// <param name="Encoding">探测到的编码实例。</param>
/// <param name="Name">可读名称（UTF-8 / UTF-16LE / GB18030）。</param>
/// <param name="HasBom">文件是否带 BOM。</param>
/// <param name="BomLength">BOM 字节数（用于流式扫描时的起始偏移）。</param>
/// <param name="Method">判定方式说明。</param>
public readonly record struct EncodingDetectionResult(Encoding Encoding, string Name, bool HasBom, int BomLength, string Method);

/// <summary>
/// TXT 编码探测器：BOM → 严格 UTF-8 校验（头/中/尾三段采样）→ GB18030 兜底。
/// 中文小说场景下 GB18030 误判代价最小，故作为最终回退。
/// </summary>
public static class EncodingDetector
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static EncodingDetectionResult Detect(string filePath, int sampleSize = 64 * 1024)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.SequentialScan);
        return Detect(fs, sampleSize);
    }

    public static EncodingDetectionResult Detect(FileStream fs, int sampleSize = 64 * 1024)
    {
        long fileLength = fs.Length;

        // 1) BOM
        var head = new byte[Math.Min(4, fileLength)];
        int headRead = fs.Read(head, 0, head.Length);
        if (headRead >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
            return new EncodingDetectionResult(new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), "UTF-8", true, 3, "BOM");
        if (headRead >= 2 && head[0] == 0xFF && head[1] == 0xFE)
            return new EncodingDetectionResult(Encoding.Unicode, "UTF-16LE", true, 2, "BOM");
        if (headRead >= 2 && head[0] == 0xFE && head[1] == 0xFF)
            return new EncodingDetectionResult(Encoding.BigEndianUnicode, "UTF-16BE", true, 2, "BOM");

        // 2) 三段采样严格 UTF-8 校验
        bool utf8 = true;
        foreach ((long start, int size) in SampleRegions(fileLength, sampleSize))
        {
            var buf = new byte[size];
            fs.Seek(start, SeekOrigin.Begin);
            int n = fs.Read(buf, 0, size);
            if (n > 0 && !IsStrictUtf8(buf, n))
            {
                utf8 = false;
                break;
            }
        }
        if (utf8)
            return new EncodingDetectionResult(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), "UTF-8", false, 0, "严格UTF-8采样校验");

        // 3) GB18030 兜底（向下兼容 GBK / GB2312）
        EncodingSetup.EnsureRegistered();
        var gb = System.Text.Encoding.GetEncoding("GB18030")
                 ?? throw new InvalidOperationException("GB18030 编码不可用，请确认 System.Text.Encoding.CodePages 已引用");
        return new EncodingDetectionResult(gb, "GB18030", false, 0, "兜底（非UTF-8）");
    }

    private static bool IsStrictUtf8(byte[] buf, int count)
    {
        if (count == 0) return true;

        // 采样区从任意字节偏移开始，头尾都可能切在多字节序列中间：
        // 头部跳过被切断的续字节（0x80-0xBF，至多 3 个）
        int begin = 0;
        while (begin < count && begin < 3 && (buf[begin] & 0xC0) == 0x80) begin++;
        if (begin >= count) return true;

        // 尾部按序列结构精确去掉可能不完整的最后一个多字节序列
        int end = count;
        if (buf[end - 1] >= 0x80)
        {
            int k = 0; // 尾部连续续字节数
            while (k < 3 && end - 1 - k > begin && (buf[end - 1 - k] & 0xC0) == 0x80) k++;
            byte b = buf[end - 1 - k];
            if (b < 0x80)
            {
                end -= k;                    // ASCII 后跟 k 个孤儿续字节
            }
            else if ((b & 0xC0) == 0xC0)     // 前导字节
            {
                int expected = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : 2;
                if (k + 1 != expected) end -= k + 1; // 序列不完整 → 整个去掉
            }
            else
            {
                end -= k + 1;                // 异常字节
            }
        }
        if (end <= begin) return true;

        try
        {
            StrictUtf8.GetString(buf, begin, end - begin);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static IEnumerable<(long Start, int Size)> SampleRegions(long fileLength, int sampleSize)
    {
        if (fileLength <= 0) yield break;
        if (fileLength <= sampleSize)
        {
            yield return (0, (int)fileLength);
            yield break;
        }
        if (fileLength <= sampleSize * 3)
        {
            int half = (int)fileLength / 2;
            yield return (0, Math.Min(sampleSize, half));
            yield return (fileLength - Math.Min(sampleSize, half), Math.Min(sampleSize, (int)half));
            yield break;
        }
        yield return (0, sampleSize);
        yield return (fileLength / 2 - sampleSize / 2, sampleSize);
        yield return (fileLength - sampleSize, sampleSize);
    }
}

using System.Text;
using InkReader.Core.Chaptering;
using InkReader.Core.EncodingDetection;
using InkReader.Core.Toc;

namespace InkReader.Core.IO;

/// <summary>打开书籍的门面：编码探测 + 章节索引 → BookContext。</summary>
public static class BookLoader
{
    public static BookContext Open(string filePath, EncodingDetectionResult? detection = null,
        IProgress<float>? progress = null, CancellationToken ct = default, TocRuleEngine? rules = null)
    {
        var det = detection ?? EncodingDetector.Detect(filePath);
        var indexer = new ChapterIndexer();
        ChapterIndex index = indexer.BuildIndex(filePath, det.Encoding, det.BomLength, progress, ct, rules);
        return new BookContext(filePath, det.Encoding, det.BomLength, index);
    }

    /// <summary>
    /// 使用缓存的章节索引直接构造上下文，跳过重新索引（打开速度从秒级降到毫秒级）。
    /// 调用方必须用文件印记（大小+mtime）确认文件自缓存以来未变更，并核对规则指纹。
    /// </summary>
    public static BookContext OpenWithIndex(string filePath, EncodingDetectionResult detection, ChapterIndex index)
        => new(filePath, detection.Encoding, detection.BomLength, index);
}

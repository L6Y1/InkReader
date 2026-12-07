namespace InkReader.Core.Chaptering;

/// <summary>整本书的章节索引。</summary>
public sealed class ChapterIndex
{
    internal ChapterIndex(List<ChapterEntry> chapters, long totalChars, long fileLength, bool isVirtual)
    {
        Chapters = chapters;
        TotalChars = totalChars;
        FileLength = fileLength;
        IsVirtual = isVirtual;
    }

    public IReadOnlyList<ChapterEntry> Chapters { get; }
    public long TotalChars { get; }
    public long FileLength { get; }
    public bool IsVirtual { get; }

    /// <summary>从持久化数据重建章节索引（章节索引缓存还原使用，调用方负责校验文件未变更）。</summary>
    public static ChapterIndex Reconstruct(IReadOnlyList<ChapterEntry> chapters,
        long totalChars, long fileLength, bool isVirtual)
        => new(new List<ChapterEntry>(chapters), totalChars, fileLength, isVirtual);

    /// <summary>按全局字符偏移定位章节（用于进度恢复），返回章节下标。</summary>
    public int FindChapterByCharOffset(long globalCharOffset)
    {
        var list = Chapters;
        if (list.Count == 0) return 0;
        int lo = 0, hi = list.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var e = list[mid];
            if (globalCharOffset < e.CharOffset) hi = mid - 1;
            else if (globalCharOffset >= e.CharOffset + e.CharLength) lo = mid + 1;
            else return mid;
        }
        return Math.Clamp(lo, 0, list.Count - 1);
    }
}

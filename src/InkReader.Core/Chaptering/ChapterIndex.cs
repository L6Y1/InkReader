namespace InkReader.Core.Chaptering;

/// <summary>整本书的章节索引。</summary>
public sealed class ChapterIndex
{
    /// <summary>首个卷头之前的章节归入的隐含组标题。</summary>
    public const string UnsectionedGroupTitle = "未分卷";

    internal ChapterIndex(List<ChapterEntry> chapters, List<ChapterGroup> groups,
        long totalChars, long fileLength, bool isVirtual,
        string rulesFingerprint = "", IReadOnlyDictionary<string, int>? ruleHits = null)
    {
        Chapters = chapters;
        Groups = groups;
        TotalChars = totalChars;
        FileLength = fileLength;
        IsVirtual = isVirtual;
        RulesFingerprint = rulesFingerprint;
        RuleHits = ruleHits ?? new Dictionary<string, int>();
    }

    public IReadOnlyList<ChapterEntry> Chapters { get; }

    /// <summary>目录分组（按原顺序）；本书完全没有卷分组时为空，目录平铺。</summary>
    public IReadOnlyList<ChapterGroup> Groups { get; }

    /// <summary>是否有卷分组（部分分卷时包含隐含「未分卷」组）。</summary>
    public bool HasGroups => Groups.Count > 0;

    public long TotalChars { get; }
    public long FileLength { get; }
    public bool IsVirtual { get; }

    /// <summary>建立本索引时目录规则的指纹（缓存校验用；无标题虚拟分章也为该指纹）。</summary>
    public string RulesFingerprint { get; }

    /// <summary>每条目录规则被接受为标题的行数（章节 + 卷）；没有命中的规则不在字典中。</summary>
    public IReadOnlyDictionary<string, int> RuleHits { get; }

    /// <summary>从持久化数据重建章节索引（章节索引缓存还原使用，调用方负责校验文件未变更）。</summary>
    public static ChapterIndex Reconstruct(IReadOnlyList<ChapterEntry> chapters,
        IReadOnlyList<ChapterGroup> groups, long totalChars, long fileLength, bool isVirtual,
        string rulesFingerprint = "", IReadOnlyDictionary<string, int>? ruleHits = null)
        => new(new List<ChapterEntry>(chapters), new List<ChapterGroup>(groups),
            totalChars, fileLength, isVirtual, rulesFingerprint, ruleHits);

    /// <summary>
    /// 扁平出口（搜索结果、书签）使用的章节名：所属分组为原文卷 / 部时加「卷名 · 」前缀；
    /// 未分卷或平铺书保持原章名。目录行不使用它（已有分组头）。
    /// </summary>
    public string QualifiedTitle(int chapterIndex)
    {
        if (chapterIndex < 0 || chapterIndex >= Chapters.Count) return string.Empty;
        var chapter = Chapters[chapterIndex];
        if (chapter.GroupIndex >= 0 && chapter.GroupIndex < Groups.Count)
        {
            var group = Groups[chapter.GroupIndex];
            if (!group.IsImplicit) return $"{group.Title} · {chapter.Title}";
        }
        return chapter.Title;
    }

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

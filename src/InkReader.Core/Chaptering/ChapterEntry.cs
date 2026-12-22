namespace InkReader.Core.Chaptering;

/// <summary>目录分组：原文卷 / 部，或章节出现在首个卷头之前时形成的隐含「未分卷」组。</summary>
public sealed class ChapterGroup
{
    public int Index { get; init; }
    public string Title { get; init; } = string.Empty;

    /// <summary>是否为隐含的「未分卷」组。</summary>
    public bool IsImplicit { get; init; }

    /// <summary>组内第一章在 Chapters 中的下标。</summary>
    public int StartChapter { get; init; }

    /// <summary>组内章节数。</summary>
    public int ChapterCount { get; init; }

    public override string ToString() => $"[{Index}] {Title} ({StartChapter}+{ChapterCount})";
}

/// <summary>章节索引条目（纯元数据，常驻内存，很小）。</summary>
public sealed class ChapterEntry
{
    public int Index { get; internal set; }
    public string Title { get; internal set; } = string.Empty;

    /// <summary>章节在文件中的起始字节偏移（含标题行）。</summary>
    public long ByteOffset { get; internal set; }

    /// <summary>章节字节长度（到下一章起始或文件末尾）。</summary>
    public long ByteLength { get; internal set; }

    /// <summary>章节起始的全局字符偏移。</summary>
    public long CharOffset { get; internal set; }

    /// <summary>章节字符数。</summary>
    public long CharLength { get; internal set; }

    /// <summary>是否为无标题时的虚拟分章。</summary>
    public bool IsVirtual { get; internal set; }

    /// <summary>所属分组下标；-1 表示本书没有卷分组（平铺目录）。</summary>
    public int GroupIndex { get; internal set; } = -1;

    /// <summary>结构单位（章 / 回 / 节 / 话 / 篇 / 集）；无编号条目与英文 Chapter 为 null。</summary>
    public ChapterUnit? Unit { get; internal set; }

    /// <summary>解析出的章号；无编号或解析失败时为 null。仅用于内部识别与判定，不用于排序。</summary>
    public int? Number { get; internal set; }

    /// <summary>创建完整条目（章节索引缓存反序列化使用）。</summary>
    public static ChapterEntry Create(int index, string title, long byteOffset, long byteLength,
        long charOffset, long charLength, bool isVirtual, int groupIndex = -1,
        ChapterUnit? unit = null, int? number = null) => new()
    {
        Index = index,
        Title = title,
        ByteOffset = byteOffset,
        ByteLength = byteLength,
        CharOffset = charOffset,
        CharLength = charLength,
        IsVirtual = isVirtual,
        GroupIndex = groupIndex,
        Unit = unit,
        Number = number,
    };

    public override string ToString() => $"[{Index}] {Title} (byte {ByteOffset}+{ByteLength})";
}

namespace InkReader.Core.Chaptering;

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

    /// <summary>创建完整条目（章节索引缓存反序列化使用）。</summary>
    public static ChapterEntry Create(int index, string title, long byteOffset, long byteLength,
        long charOffset, long charLength, bool isVirtual) => new()
    {
        Index = index,
        Title = title,
        ByteOffset = byteOffset,
        ByteLength = byteLength,
        CharOffset = charOffset,
        CharLength = charLength,
        IsVirtual = isVirtual,
    };

    public override string ToString() => $"[{Index}] {Title} (byte {ByteOffset}+{ByteLength})";
}

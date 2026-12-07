namespace InkReader.Core.Search;

/// <summary>全文搜索命中项。</summary>
public readonly record struct SearchHit(
    int ChapterIndex,
    int ChapterCharOffset,
    long GlobalCharOffset,
    string Excerpt);

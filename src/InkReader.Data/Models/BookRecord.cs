namespace InkReader.Data.Models;

/// <summary>书架条目（含最近一次阅读进度，供书架列表展示）。</summary>
public sealed record BookRecord(
    long Id,
    string FilePath,
    string Title,
    long FileSize,
    long TotalChars,
    string? EncodingName,
    DateTimeOffset AddedAt,
    DateTimeOffset? LastReadAt,
    ProgressSnapshot? Progress);

/// <summary>阅读位置快照：章节下标 + 章内全局字符偏移 + 全书百分比。</summary>
public sealed record ProgressSnapshot(
    int ChapterIndex,
    long ChapterCharOffset,
    double Percent,
    DateTimeOffset UpdatedAt);
